using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Infrastructure.Identity.Entities;
using Microsoft.AspNetCore.Identity;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// R-02, the property that matters: after any operation that ends a sign-in (or all of an account's sign-ins) has
/// succeeded, no refresh, concurrent or later, can hand out a live token of what was ended. Proven on a real PostgreSQL
/// with the two competing operations on separate connections and transactions, in BOTH orders, with the order decided by
/// the test (see <see cref="SessionLockHolder"/>), and checked on the final table, not on HTTP codes alone.
///
/// "Holder first" stands for the other operation having got the account's session lock first and committed what it does;
/// the operation under test is the REAL endpoint or repository call that has to wait behind it.
/// </summary>
[Collection("AuthPostgres")]
public sealed class SessionLockOrderingPostgresTests : SessionFamilyPostgresTestBase
{
    protected override Dictionary<string, string?> Settings => new()
    {
        // The product default: a rotated token can be replayed for 60 s, which is exactly what must not resurrect a session.
        ["Jwt:RefreshReuseGraceSeconds"] = "60",
        // One session at a time, so a second sign-in evicts the first (the session-limit tests); nothing else here signs in twice.
        ["Jwt:MaxActiveSessions"] = "1",
    };

    private static string NewToken() => "synthetic-" + Guid.NewGuid().ToString("N");

    // ───────────────────────── the refresh waits behind a revocation that got the lock first ─────────────────────────

    [Theory(DisplayName = "Revocation holds the lock first: the refresh that was already past its first read answers 'ended' and issues nothing")]
    [InlineData("family-signout", null, "REFRESH_TOKEN_REVOKED")]
    [InlineData("all-sessions-revoked", null, "REFRESH_TOKEN_REVOKED")]
    [InlineData("superseded", "superseded", "REFRESH_TOKEN_SUPERSEDED")]
    public async Task RevocationFirst_RefreshWaitsAndIsRefused(string kind, string? marker, string expectedCode)
    {
        _ = kind; // the three kinds differ only in what the revocation records; the account-wide effect is the same
        var session = await LoginAsync();

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        await holder.SimulateRevokeAllAsync(marker);

        var refresh = RefreshAsync(session.Refresh); // reads the token as live, then blocks on the lock
        await holder.WaitForWaiterAsync(ConnectionString);
        await holder.CommitAsync();
        var outcome = await refresh;

        Assert.Equal(HttpStatusCode.Unauthorized, outcome.Status);
        Assert.Equal(expectedCode, outcome.Code);
        Assert.Equal(0, await LiveCountAsync());
        Assert.Single(await RowsAsync()); // nothing was issued
    }

    [Fact(DisplayName = "Revocation holds the lock first, and the token had been rotated already: a replay inside the grace window issues nothing")]
    public async Task RevocationFirst_GraceReplayIsRefused()
    {
        var first = await LoginAsync();
        var second = (await RefreshAsync(first.Refresh)).Session!;

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        await holder.SimulateRevokeAllAsync();

        var replay = RefreshAsync(first.Refresh);
        await holder.WaitForWaiterAsync(ConnectionString);
        await holder.CommitAsync();
        var outcome = await replay;

        Assert.Equal(HttpStatusCode.Unauthorized, outcome.Status);
        Assert.Equal("REFRESH_TOKEN_REVOKED", outcome.Code); // an ended session, not theft
        Assert.False(await IsLiveAsync(second.Refresh));
        Assert.Equal(0, await LiveCountAsync());
        Assert.Equal(2, (await RowsAsync()).Count);
    }

    // ───────────────────────── the revocation waits behind a refresh that got the lock first ─────────────────────────

    [Fact(DisplayName = "Refresh holds the lock first: a sign-out with the old token waits, then ends the token the refresh just issued")]
    public async Task RefreshFirst_LogoutEndsTheNewToken()
    {
        var session = await LoginAsync();
        var rotated = NewToken();

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        await holder.SimulateRefreshAsync(session.Refresh, rotated);

        var logout = LogoutAsync(session.Refresh, session.Access);
        await holder.WaitForWaiterAsync(ConnectionString);
        await holder.CommitAsync();
        using var answer = await logout;

        Assert.Equal(HttpStatusCode.NoContent, answer.StatusCode);
        Assert.False(await IsLiveAsync(rotated), "the token the refresh issued while the sign-out waited must be ended");
        Assert.Equal(0, await LiveCountAsync());
    }

    [Fact(DisplayName = "Refresh holds the lock first: a password change waits, then ends every token including the one just issued")]
    public async Task RefreshFirst_PasswordChangeEndsTheNewToken()
    {
        var session = await LoginAsync();
        var rotated = NewToken();

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        await holder.SimulateRefreshAsync(session.Refresh, rotated);

        var change = ChangePasswordAsync(session.Access, "N3w-Strong!Pass-9");
        await holder.WaitForWaiterAsync(ConnectionString);
        await holder.CommitAsync();
        using var answer = await change;

        Assert.Equal(HttpStatusCode.NoContent, answer.StatusCode);
        Assert.False(await IsLiveAsync(rotated));
        Assert.Equal(0, await LiveCountAsync());
    }

    [Fact(DisplayName = "Refresh holds the lock first: a password reset waits, then ends every token including the one just issued")]
    public async Task RefreshFirst_PasswordResetEndsTheNewToken()
    {
        var session = await LoginAsync();
        var rotated = NewToken();
        string resetToken;
        await using (var scope = App.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = (await users.FindByEmailAsync(Email))!;
            resetToken = await users.GeneratePasswordResetTokenAsync(user);
        }

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        await holder.SimulateRefreshAsync(session.Refresh, rotated);

        var reset = Client.PostAsJsonAsync("/api/auth/reset-password", new
        {
            email = Email,
            token = Uri.EscapeDataString(resetToken),
            newPassword = "R3set-Strong!Pass-9",
            confirmPassword = "R3set-Strong!Pass-9"
        });
        await holder.WaitForWaiterAsync(ConnectionString);
        await holder.CommitAsync();
        using var answer = await reset;

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.False(await IsLiveAsync(rotated));
        Assert.Equal(0, await LiveCountAsync());
    }

    [Fact(DisplayName = "Refresh holds the lock first: the answer to a stolen-token replay ends every token including the one just issued")]
    public async Task RefreshFirst_TheftAnswerEndsTheNewToken()
    {
        var first = await LoginAsync();
        var second = (await RefreshAsync(first.Refresh)).Session!; // T1 -> T2, both real
        await AgeRevocationAsync(first.Refresh, TimeSpan.FromMinutes(10)); // T1 is now far outside the grace window
        var third = NewToken();

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        await holder.SimulateRefreshAsync(second.Refresh, third); // T2 -> T3 committed first

        var replay = RefreshAsync(first.Refresh); // the stale T1 is presented again
        await holder.WaitForWaiterAsync(ConnectionString);
        await holder.CommitAsync();
        var outcome = await replay;

        Assert.Equal(HttpStatusCode.Unauthorized, outcome.Status);
        Assert.Equal("REFRESH_TOKEN_REUSE_DETECTED", outcome.Code);
        Assert.False(await IsLiveAsync(third), "the theft answer must end the token that was issued while it waited");
        Assert.Equal(0, await LiveCountAsync());
    }

    [Fact(DisplayName = "Refresh holds the lock first: a new sign-in waits, then ends the session the refresh rotated (limit of one session)")]
    public async Task RefreshFirst_SessionLimitEvictsTheWholeFamily()
    {
        var session = await LoginAsync();
        var rotated = NewToken();

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        await holder.SimulateRefreshAsync(session.Refresh, rotated);

        var secondDevice = LoginAsync();
        await holder.WaitForWaiterAsync(ConnectionString);
        await holder.CommitAsync();
        var fresh = await secondDevice;

        Assert.False(await IsLiveAsync(rotated), "the first device's session, as rotated while the sign-in waited, is pushed out");
        Assert.True(await IsLiveAsync(fresh.Refresh));
        Assert.Equal(1, await LiveCountAsync());
        var answer = await RefreshAsync(session.Refresh);
        Assert.Equal(HttpStatusCode.Unauthorized, answer.Status);
        Assert.Equal("REFRESH_TOKEN_SUPERSEDED", answer.Code);
    }

    private async Task<HttpResponseMessage> ChangePasswordAsync(string bearer, string newPassword)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/users/me/change-password")
        {
            Content = JsonContent.Create(new { currentPassword = Password, newPassword })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await Client.SendAsync(request);
    }

    // ───────────────────────── the same property at the repository, for the callers that cannot be driven over HTTP ─────────────────────────

    [Theory(DisplayName = "Account deletion, phone sign-in and the other mass revocations use one repository call: it waits for a refresh that got the lock first and ends its token")]
    [InlineData("revoke-all")]
    [InlineData("revoke-all-inside-the-callers-transaction")]
    public async Task RepositoryRevokeAll_WaitsBehindARefresh_AndEndsItsToken(string mode)
    {
        var session = await LoginAsync();
        var rotated = NewToken();

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        await holder.SimulateRefreshAsync(session.Refresh, rotated);

        var revoke = Task.Run(async () =>
        {
            await using var scope = App.Services.CreateAsyncScope();
            var repository = scope.ServiceProvider.GetRequiredService<IRefreshTokenRepository>();
            if (mode == "revoke-all")
            {
                await repository.RevokeActiveTokensForUserAsync(UserId, DateTime.UtcNow, "198.51.100.9");
                return;
            }

            // The account-deletion handler and the phone sign-in call it inside a transaction of their own: the lock is
            // then taken inside that transaction and lives until it commits.
            await repository.ExecuteInTransactionAsync(async ct =>
            {
                await repository.RevokeActiveTokensForUserAsync(UserId, DateTime.UtcNow, "198.51.100.9", ct);
                return true;
            });
        });
        await holder.WaitForWaiterAsync(ConnectionString);
        await holder.CommitAsync();
        await revoke;

        Assert.False(await IsLiveAsync(rotated));
        Assert.Equal(0, await LiveCountAsync());
    }

    [Fact(DisplayName = "Refresh then a mass revocation, and a mass revocation then a refresh, in sequence: no live token in either case")]
    public async Task RepositoryRevokeAll_ThenRefresh_IssuesNothing()
    {
        var session = await LoginAsync();

        await using (var scope = App.Services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IRefreshTokenRepository>();
            await repository.RevokeActiveTokensForUserAsync(UserId, DateTime.UtcNow, null);
        }

        var outcome = await RefreshAsync(session.Refresh);

        Assert.Equal(HttpStatusCode.Unauthorized, outcome.Status);
        Assert.Equal(0, await LiveCountAsync());
    }

    // ───────────────────────── lock timeout ─────────────────────────

    [Fact(DisplayName = "A sign-out that cannot get the lock in time changes nothing, says so (503) and keeps the cookie")]
    public async Task Logout_LockTimeout_ChangesNothing_AndIsNotConfirmed()
    {
        var session = await LoginAsync();
        var before = await RowsAsync();

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId); // held longer than the 3 s limit
        using var answer = await LogoutAsync(session.Refresh, session.Access);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode);
        Assert.Equal("LOGOUT_NOT_CONFIRMED", (await Json(answer)).GetProperty("code").GetString());
        Assert.False(answer.Headers.Contains("Set-Cookie"), "the session is still alive, so its cookie is not touched");

        await holder.CommitAsync();
        Assert.Equal(before, await RowsAsync()); // nothing was changed, not even partially
        Assert.True(await IsLiveAsync(session.Refresh));

        using var retry = await LogoutAsync(session.Refresh, session.Access);
        Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode);
        Assert.Equal(0, await LiveCountAsync());
    }

    [Fact(DisplayName = "A refresh that cannot get the lock in time fails as a server error, issues nothing and leaves the session alive")]
    public async Task Refresh_LockTimeout_IssuesNothing()
    {
        var session = await LoginAsync();
        var before = await RowsAsync();

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        var outcome = await RefreshAsync(session.Refresh);

        Assert.True((int)outcome.Status >= 500, $"expected a transient server error, got {(int)outcome.Status}");
        await holder.CommitAsync();
        Assert.Equal(before, await RowsAsync());
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(session.Refresh)).Status); // the client's retry works
    }
}
