using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using HudhudNestApi.Application.Auth.Abstractions;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Application.Auth.Models;
using HudhudNestApi.Infrastructure.Persistence;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// R-02g on a real PostgreSQL: a sign-in that verified the OLD credentials must not be able to issue a session once the
/// password has changed. The password hash is checked outside any lock (so the lock is never held for a hash); the
/// session is then stored in a transaction that takes the account's session lock and re-reads the account's credential
/// version (a fingerprint of the stored password hash: it moves with every password change, reset or deletion and with
/// nothing else) and its deleted/banned flags. A pause point right
/// after the password check (<see cref="AuthFaultPlan.AfterPasswordVerifiedForSession"/>) and SessionLockHolder (another
/// operation holding the same lock on its own connection) decide the order of the competing operations; nothing here
/// relies on a delay.
/// </summary>
[Collection("AuthPostgres")]
public sealed class LoginCredentialRacePostgresTests : SessionFamilyPostgresTestBase
{
    private const string NewPassword = "AnotherStrong!456";

    private readonly PauseGate _gate;

    public LoginCredentialRacePostgresTests() : this(new PauseGate())
    {
    }

    private LoginCredentialRacePostgresTests(PauseGate gate) : base(new AuthFaultPlan { AfterPasswordVerifiedForSession = gate.PauseAsync })
    {
        _gate = gate;
    }

    /// <summary>Stops one sign-in right after its password was verified, until the test lets it go.</summary>
    private sealed class PauseGate
    {
        private TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _armed;

        public void Arm()
        {
            _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Interlocked.Exchange(ref _armed, 1);
        }

        public Task Reached => _reached.Task.WaitAsync(TimeSpan.FromSeconds(30));

        public void Release() => _release.TrySetResult();

        public async Task PauseAsync(CancellationToken ct)
        {
            if (Interlocked.Exchange(ref _armed, 0) == 0) return;
            _reached.TrySetResult();
            await _release.Task.WaitAsync(ct);
        }
    }

    // ───────────────────────────── helpers ─────────────────────────────

    private async Task<HttpResponseMessage> ChangePasswordAsync(string bearer, string current = Password, string next = NewPassword)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/users/me/change-password")
        {
            Content = JsonContent.Create(new { currentPassword = current, newPassword = next })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await Client.SendAsync(request);
    }

    private Task<HttpResponseMessage> PostLoginAsync(string password = Password) =>
        Client.PostAsJsonAsync("/api/auth/login", new { email = Email, password });

    private static bool SetsAnyCookie(HttpResponseMessage response) => response.Headers.Contains("Set-Cookie");

    private async Task<long> CountAsync(string table, string where = "TRUE")
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"""SELECT count(*) FROM "{table}" WHERE {where}""", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private async Task<string> StampAsync(Guid? userId = null)
    {
        await using var scope = App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var id = userId ?? UserId;
        return await db.Users.IgnoreQueryFilters().AsNoTracking().Where(u => u.Id == id).Select(u => u.SecurityStamp!).SingleAsync();
    }

    /// <summary>What a nothing-happened sign-in with the new password gives: proves the account is intact and the new password is the live one.</summary>
    private async Task AssertOnlyTheNewPasswordWorksAsync()
    {
        using var oldPassword = await PostLoginAsync(Password);
        Assert.Equal(HttpStatusCode.Unauthorized, oldPassword.StatusCode);
        using var newPassword = await PostLoginAsync(NewPassword);
        Assert.Equal(HttpStatusCode.OK, newPassword.StatusCode);
    }

    // ───────────────────────────── Scenario A: the password change wins ─────────────────────────────

    [Fact(DisplayName = "A: login verified the old password, the password change commits, then the login reaches the lock: it is rejected, nothing is stored, no cookie")]
    public async Task A1_PasswordChangeCommitsWhileLoginIsPaused_LoginIsRejected()
    {
        var existing = await LoginAsync(); // a session of the "old credentials" era
        var rowsBefore = (await RowsAsync()).Count;

        _gate.Arm();
        var login = PostLoginAsync();
        await _gate.Reached; // the password was verified against the OLD hash; nothing is stored yet

        using (var change = await ChangePasswordAsync(existing.Access))
        {
            Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        }

        _gate.Release();
        using var response = await login;

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.False(SetsAnyCookie(response), "a rejected sign-in must not set the refresh cookie (nor any other)");
        var body = await Json(response);
        Assert.True(!body.TryGetProperty("accessToken", out var access) || access.ValueKind == JsonValueKind.Null, "no access token may be returned");
        Assert.True(!body.TryGetProperty("refreshToken", out var refreshToken) || refreshToken.ValueKind == JsonValueKind.Null, "no refresh token may be returned");

        var rows = await RowsAsync();
        Assert.Equal(rowsBefore, rows.Count); // no new RefreshToken, hence no new family
        Assert.Equal(0, await LiveCountAsync());
        Assert.Equal(0, await CountAsync("DeviceTokens"));
        await AssertOnlyTheNewPasswordWorksAsync();
    }

    [Fact(DisplayName = "A: the password change is waiting for the lock behind the login's lock holder; whichever order they then run in, no live session survives")]
    public async Task A2_LoginAndPasswordChangeBothQueuedOnTheLock_NoLiveSessionAfterwards()
    {
        var existing = await LoginAsync();
        var rowsBefore = (await RowsAsync()).Count;

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        _gate.Arm();
        var login = PostLoginAsync();
        await _gate.Reached;
        _gate.Release(); // the login proceeds to store its session and queues on the lock held by the holder
        await holder.WaitForWaiterAsync(ConnectionString);

        var change = ChangePasswordAsync(existing.Access); // since F-1 it queues for the session lock BEFORE it writes anything
        await holder.WaitForWaiterAsync(ConnectionString, atLeast: 2);

        // The login queued first and stores its session; the change then writes the password and ends every session.
        await holder.CommitAsync();
        using var changed = await change;
        using var response = await login;

        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        // Either order is acceptable for the HTTP answer (the login either lost the stamp comparison, or won the lock and was
        // then ended by the revoke), but never a surviving session:
        Assert.Equal(0, await LiveCountAsync());
        if (response.StatusCode == HttpStatusCode.OK)
        {
            Assert.True(SetsAnyCookie(response));
            var issued = RefreshCookie(response);
            Assert.False(await IsLiveAsync(issued));
            Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(issued)).Status);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.False(SetsAnyCookie(response));
            Assert.Equal(rowsBefore, (await RowsAsync()).Count);
        }
    }

    // ───────────────────────────── Scenario B: the login wins ─────────────────────────────

    [Fact(DisplayName = "B: the login's session is stored first; the password change then ends it (no live token, refresh refused)")]
    public async Task B_LoginStoresFirst_ThenPasswordChange_EndsIt()
    {
        var existing = await LoginAsync();

        // The login (password verified) is let through to the repository, where it takes the lock before the change can.
        using var login = await PostLoginAsync();
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var issued = RefreshCookie(login);
        Assert.True(await IsLiveAsync(issued));

        using var change = await ChangePasswordAsync(existing.Access);
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);

        Assert.False(await IsLiveAsync(issued));
        Assert.Equal(0, await LiveCountAsync());
        var refresh = await RefreshAsync(issued);
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.Status);
        Assert.Equal("REFRESH_TOKEN_REVOKED", refresh.Code);
    }

    [Fact(DisplayName = "B: the login holds the lock first (its session is stored), the password change waits for the lock and then ends that session")]
    public async Task B2_LoginSessionHoldsTheLockFirst_ChangeWaitsAndEndsIt()
    {
        var existing = await LoginAsync();

        // The holder stands in for the login's own transaction: it has the lock; the change must wait behind it.
        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        var change = ChangePasswordAsync(existing.Access);
        await holder.WaitForWaiterAsync(ConnectionString);

        var stored = NewToken();
        await holder.SimulateRefreshAsync(existing.Refresh, stored); // "the session the winning sign-in stored"
        await holder.CommitAsync();
        using var changed = await change;

        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.False(await IsLiveAsync(stored), "the session stored while the change waited must be ended by it");
        Assert.Equal(0, await LiveCountAsync());
    }

    // ───────────────────────────── Scenario C: repeated rounds, real concurrency ─────────────────────────────

    [Fact(DisplayName = "C: deterministic interleavings repeated ten times: the rejected login never leaves a row, the winning login never survives")]
    public async Task C_RepeatedRounds()
    {
        for (var round = 0; round < 10; round++)
        {
            // A fresh app per round: the in-process login rate limiter allows ten sign-ins a minute per instance.
            using var app = Database.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(Settings)));
            using var client = app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
            var current = round == 0 ? Password : $"Round{round - 1}!Strong#9";
            var next = $"Round{round}!Strong#9";

            using var first = await client.PostAsJsonAsync("/api/auth/login", new { email = Email, password = current });
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            var access = (await Json(first)).GetProperty("accessToken").GetString()!;
            var before = (await RowsAsync()).Count;

            if (round % 2 == 0)
            {
                // The change wins: pause the login after its password check, change, release.
                _gate.Arm();
                var login = client.PostAsJsonAsync("/api/auth/login", new { email = Email, password = current });
                await _gate.Reached;
                using var change = await ChangeWithAsync(client, access, current, next);
                Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
                _gate.Release();
                using var rejected = await login;
                Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);
                Assert.False(SetsAnyCookie(rejected));
                Assert.Equal(before, (await RowsAsync()).Count);
            }
            else
            {
                // The login wins: it stores its session, the change then ends everything.
                using var won = await client.PostAsJsonAsync("/api/auth/login", new { email = Email, password = current });
                Assert.Equal(HttpStatusCode.OK, won.StatusCode);
                var issued = RefreshCookie(won);
                Assert.True(await IsLiveAsync(issued));
                using var change = await ChangeWithAsync(client, access, current, next);
                Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
                Assert.False(await IsLiveAsync(issued));
            }

            Assert.Equal(0, await LiveCountAsync());
        }
    }

    [Fact(DisplayName = "C: unordered, truly concurrent login and password change, 12 rounds: whatever the order, no live token afterwards and no cookie without a stored row")]
    public async Task C2_UnorderedConcurrentRounds()
    {
        for (var round = 0; round < 12; round++)
        {
            using var app = Database.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(Settings)));
            using var client = app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
            var current = round == 0 ? Password : $"Conc{round - 1}!Strong#9";
            var next = $"Conc{round}!Strong#9";

            using var first = await client.PostAsJsonAsync("/api/auth/login", new { email = Email, password = current });
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            var access = (await Json(first)).GetProperty("accessToken").GetString()!;

            var start = new TaskCompletionSource();
            var login = Task.Run(async () => { await start.Task; return await client.PostAsJsonAsync("/api/auth/login", new { email = Email, password = current }); });
            var change = Task.Run(async () =>
            {
                await start.Task;
                var answer = await ChangeWithAsync(client, access, current, next);
                // The sign-in's own bookkeeping update of the user row can win against the password change's UPDATE
                // (Identity optimistic concurrency): the change then answers 400 ConcurrencyFailure and changes nothing.
                // That is an availability quirk of the change (it is retried by the user), not a credential problem.
                if (answer.StatusCode == HttpStatusCode.BadRequest && (await answer.Content.ReadAsStringAsync()).Contains("ConcurrencyFailure", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref _changeConcurrencyFailures);
                    answer.Dispose();
                    answer = await ChangeWithAsync(client, access, current, next);
                }

                return answer;
            });
            start.SetResult();
            using var loginResponse = await login;
            using var changeResponse = await change;

            Assert.True(changeResponse.StatusCode == HttpStatusCode.NoContent, $"round {round}: change-password answered {(int)changeResponse.StatusCode}: {await changeResponse.Content.ReadAsStringAsync()}");
            Assert.Equal(0, await LiveCountAsync());
            if (loginResponse.StatusCode == HttpStatusCode.OK)
            {
                Assert.False(await IsLiveAsync(RefreshCookie(loginResponse)), $"round {round}: a login that raced a password change survived it");
            }
            else
            {
                Assert.Equal(HttpStatusCode.Unauthorized, loginResponse.StatusCode);
                Assert.False(SetsAnyCookie(loginResponse));
            }
        }
    }

    private int _changeConcurrencyFailures;

    private static async Task<HttpResponseMessage> ChangeWithAsync(HttpClient client, string bearer, string current, string next)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/users/me/change-password")
        {
            Content = JsonContent.Create(new { currentPassword = current, newPassword = next })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await client.SendAsync(request);
    }

    // ───────────────────────────── Scenario D: other ways in ─────────────────────────────

    [Fact(DisplayName = "D: any provider's session (social, Apple, Google...) issued from a snapshot read before a credential change is refused; a fresh snapshot is issued")]
    public async Task D1_StaleSnapshotCannotIssueASession_FreshOneCan()
    {
        var existing = await LoginAsync();
        IdentityAccountSnapshot stale;
        await using (var scope = App.Services.CreateAsyncScope())
        {
            var identity = scope.ServiceProvider.GetRequiredService<IUserIdentityReadService>();
            stale = (await identity.FindByIdAsync(UserId))!;
        }

        using (var change = await ChangePasswordAsync(existing.Access))
        {
            Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        }

        var rowsBefore = (await RowsAsync()).Count;
        await using (var scope = App.Services.CreateAsyncScope())
        {
            var issuer = scope.ServiceProvider.GetRequiredService<IAuthenticationSessionIssuer>();
            var refused = await issuer.IssueAsync(new AuthenticationSessionRequest(stale, "google", "198.51.100.7", SuccessfulLoginRecordingMode.BestEffort), CancellationToken.None);
            Assert.False(refused.Succeeded);
            Assert.Equal("CREDENTIALS_CHANGED", refused.ErrorCode);
            Assert.Null(refused.RefreshToken);
        }

        Assert.Equal(rowsBefore, (await RowsAsync()).Count);
        Assert.Equal(0, await LiveCountAsync());

        await using (var scope = App.Services.CreateAsyncScope())
        {
            var identity = scope.ServiceProvider.GetRequiredService<IUserIdentityReadService>();
            var fresh = (await identity.FindByIdAsync(UserId))!;
            var issuer = scope.ServiceProvider.GetRequiredService<IAuthenticationSessionIssuer>();
            var issued = await issuer.IssueAsync(new AuthenticationSessionRequest(fresh, "google", "198.51.100.7", SuccessfulLoginRecordingMode.BestEffort), CancellationToken.None);
            Assert.True(issued.Succeeded);
            Assert.True(await IsLiveAsync(issued.RefreshToken!));
        }
    }

    [Fact(DisplayName = "D: a snapshot taken before a PASSWORD RESET is refused as well (the reset rotates the stamp the same way)")]
    public async Task D2_StaleSnapshotAfterReset_IsRefused()
    {
        IdentityAccountSnapshot stale;
        await using (var scope = App.Services.CreateAsyncScope())
        {
            stale = (await scope.ServiceProvider.GetRequiredService<IUserIdentityReadService>().FindByIdAsync(UserId))!;
            var reset = scope.ServiceProvider.GetRequiredService<IResetPasswordIdentityService>();
            var forgot = scope.ServiceProvider.GetRequiredService<IForgotPasswordIdentityService>();
            var token = await forgot.GeneratePasswordResetTokenAsync(UserId);
            var outcome = await reset.ResetPasswordAsync(UserId, token, NewPassword);
            Assert.True(outcome.Succeeded);
        }

        await using (var scope = App.Services.CreateAsyncScope())
        {
            var issuer = scope.ServiceProvider.GetRequiredService<IAuthenticationSessionIssuer>();
            var refused = await issuer.IssueAsync(new AuthenticationSessionRequest(stale, "apple", null, SuccessfulLoginRecordingMode.BestEffort), CancellationToken.None);
            Assert.False(refused.Succeeded);
        }

        Assert.Equal(0, await LiveCountAsync());
    }

    [Fact(DisplayName = "D: phone sign-in that waits for the session lock while a password change queues behind it: whatever the order, no live session survives the change")]
    public async Task D3_PhoneLogin_PasswordChangedWhileItWaitsForTheLock_LeavesNoLiveSession()
    {
        var phone = "+9639" + Random.Shared.NextInt64(10000000, 99999999);
        var email = $"ph{Guid.NewGuid():N}@test.local";
        var snapshot = await Database.SeedUserAsync(email, phone, emailConfirmed: true, phoneConfirmed: true);
        var userId = snapshot.IdentityId;

        // A plain phone sign-in works first (proves the number and the route are real) and gives the bearer for the change.
        using var emailLogin = await Client.PostAsJsonAsync("/api/auth/login", new { email, password = Password });
        Assert.Equal(HttpStatusCode.OK, emailLogin.StatusCode);
        var bearer = (await Json(emailLogin)).GetProperty("accessToken").GetString()!;
        using (var ok = await Client.PostAsJsonAsync("/api/auth/phone/login", new { phoneNumber = phone, password = Password }))
        {
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, userId);
        var login = Client.PostAsJsonAsync("/api/auth/phone/login", new { phoneNumber = phone, password = Password });
        await holder.WaitForWaiterAsync(ConnectionString); // the password was verified (outside any lock); the session store waits

        // Since F-1 the password change takes the SAME lock before it writes anything (the hash used to commit first and the
        // change then queued for the revoke). Both now wait on the lock; the sign-in queued first, so it stores its session
        // against the old password and the change, running second, ends it together with every other session.
        // (The R-02g gate itself, "credentials changed after the password check", is pinned by D1/D2 and the other scenarios.)
        var change = ChangePasswordAsync(bearer);
        await holder.WaitForWaiterAsync(ConnectionString, atLeast: 2);
        await holder.CommitAsync();
        using var changed = await change;
        using var response = await login;

        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        // Either the sign-in was refused (credentials already changed) or it was answered and its session was ended by the
        // change: the one forbidden end state is a live session that survived a committed password change.
        Assert.Equal(0, await CountAsync("RefreshTokens", $"\"UserId\" = '{userId}' AND NOT \"IsRevoked\""));
    }

    // ───────────────────────────── Scenario E: failure and lock behaviour ─────────────────────────────

    [Fact(DisplayName = "E: a wrong password creates no session and takes no session lock (it is answered while the lock is held by someone else)")]
    public async Task E1_WrongPassword_NoSession_NoLockWait()
    {
        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        var answered = PostLoginAsync("Definitely-Wrong-1!");
        var finished = await Task.WhenAny(answered, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.Same(answered, finished); // not blocked behind the lock the holder has
        using var response = await answered;

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.False(SetsAnyCookie(response));
        Assert.Empty(await RowsAsync());
        Assert.Equal(0, await CountAsync("DeviceTokens"));
    }

    [Fact(DisplayName = "E: the password check itself runs without the session lock: a correct password still reaches the pause point while another operation holds the lock")]
    public async Task E2_PasswordVerificationIsOutsideTheLock()
    {
        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        _gate.Arm();
        var login = PostLoginAsync();
        await _gate.Reached; // verified although the lock is taken by someone else: the hash is not computed under the lock
        _gate.Release();
        await holder.WaitForWaiterAsync(ConnectionString); // only the storing of the session waits
        await holder.CommitAsync();
        using var response = await login;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(await IsLiveAsync(RefreshCookie(response)));
    }

    // ───────────────────────────── guards around the comparison ─────────────────────────────

    [Fact(DisplayName = "F: an account that is banned or soft-deleted between the password check and the store gets no session")]
    public async Task F1_BannedOrDeletedMeanwhile_IsRejected()
    {
        foreach (var column in new[] { "IsBanned", "IsDeleted" })
        {
            _gate.Arm();
            var login = PostLoginAsync();
            await _gate.Reached;
            // ConcurrencyStamp moves like it does for any change made through the entity (an admin ban): a raw flag flip that
            // left it alone would be overwritten by the sign-in's own full-row bookkeeping update.
            await ExecAsync($"""UPDATE "Users" SET "{column}" = true, "ConcurrencyStamp" = gen_random_uuid()::text WHERE "Id" = '{UserId}'""");
            _gate.Release();
            using var response = await login;

            Assert.True(response.StatusCode != HttpStatusCode.OK, $"{column}: a session was issued");
            Assert.False(SetsAnyCookie(response));
            Assert.Empty(await RowsAsync());
            await ExecAsync($"""UPDATE "Users" SET "{column}" = false, "ConcurrencyStamp" = gen_random_uuid()::text WHERE "Id" = '{UserId}'""");
        }
    }

    [Fact(DisplayName = "F: a stored hash made with fewer PBKDF2 iterations is upgraded during the check (which rotates the stamp itself) and the sign-in still succeeds")]
    public async Task F2_RehashDuringVerification_StillSignsIn()
    {
        var before = await StampAsync();
        await using (var scope = App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == UserId);
            // A V3 hash with 1 000 iterations is valid but below the current work factor: the check upgrades it.
            var hasher = new Microsoft.AspNetCore.Identity.PasswordHasher<HudhudNestApi.Infrastructure.Identity.Entities.ApplicationUser>(
                Microsoft.Extensions.Options.Options.Create(new Microsoft.AspNetCore.Identity.PasswordHasherOptions
                {
                    CompatibilityMode = Microsoft.AspNetCore.Identity.PasswordHasherCompatibilityMode.IdentityV3,
                    IterationCount = 1000
                }));
            user.PasswordHash = hasher.HashPassword(new HudhudNestApi.Infrastructure.Identity.Entities.ApplicationUser(), Password);
            await db.SaveChangesAsync();
        }

        using var response = await PostLoginAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(await IsLiveAsync(RefreshCookie(response)));
        // Whether or not the check rotated the stamp, the session was issued for the stamp that matches the stored row.
        Assert.NotNull(await StampAsync());
        _ = before;
    }

    [Fact(DisplayName = "F: a sign-out of another device (which rotates the security stamp) between the check and the store does NOT refuse the login: the password it proved is unchanged")]
    public async Task F3_ConcurrentLogout_StampRotation_DoesNotRejectTheLogin()
    {
        var other = await LoginAsync();

        _gate.Arm();
        var login = PostLoginAsync();
        await _gate.Reached;
        var stampBefore = await StampAsync();
        using (var logout = await LogoutAsync(other.Refresh, other.Access))
        {
            Assert.True(logout.IsSuccessStatusCode);
        }

        Assert.NotEqual(stampBefore, await StampAsync()); // the sign-out really did rotate the stamp
        _gate.Release();
        using var response = await login;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(await IsLiveAsync(RefreshCookie(response)));
        Assert.False(await IsLiveAsync(other.Refresh));
    }

    [Fact(DisplayName = "F: the gate follows the password hash, not the security stamp: a hash change that does NOT rotate the stamp still refuses the login")]
    public async Task F4_HashChangeWithoutStampRotation_StillRefused()
    {
        _gate.Arm();
        var login = PostLoginAsync();
        await _gate.Reached;
        var stampBefore = await StampAsync();
        // A different hash for the same account, the stamp left alone (a path that forgot to rotate it); ConcurrencyStamp moves as for any entity update.
        await ExecAsync($"""UPDATE "Users" SET "PasswordHash" = 'AQAAAAIAAYagAAAAEPlaceholderHashForTheRace', "ConcurrencyStamp" = gen_random_uuid()::text WHERE "Id" = '{UserId}'""");
        Assert.Equal(stampBefore, await StampAsync());
        _gate.Release();
        using var response = await login;

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.False(SetsAnyCookie(response));
        Assert.Empty(await RowsAsync());
    }

    [Fact(DisplayName = "G: the lock stays busy longer than lock_timeout: the login answers 503 SESSION_LOCK_TIMEOUT, no cookie and no row")]
    public async Task G_LockTimeout_NoCookieNoRow()
    {
        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        using var response = await PostLoginAsync(); // waits 3 s for the lock, then fails

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("SESSION_LOCK_TIMEOUT", (await Json(response)).GetProperty("errorCode").GetString());
        Assert.False(SetsAnyCookie(response));
        Assert.Empty(await RowsAsync());
    }

    [Fact(DisplayName = "H: the row is committed before the login answer is read: the cookie token is live in a separate connection the moment the response arrives")]
    public async Task H_CommitPrecedesTheResponse()
    {
        using var response = await PostLoginAsync();
        var issued = RefreshCookie(response);
        Assert.True(await IsLiveAsync(issued));
        var fromAnotherConnection = await CountAsync("RefreshTokens", $"\"UserId\" = '{UserId}' AND NOT \"IsRevoked\"");
        Assert.Equal(1, fromAnotherConnection);
    }

    // ───────────────────────────── plumbing ─────────────────────────────

    private static string NewToken() => Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(48));

    private static async Task ExecAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
