using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using HudhudNestApi.Infrastructure.Identity.Entities;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// F-1: a password change (and the other credential changes that end every session) must never leave the account in the
/// state "the new password works AND a refresh token from before the change still works". Before the fix the password
/// was committed first and the sessions were ended afterwards, in a second step that needs the account's session lock:
/// when that lock (or a row lock) timed out, the request failed with a 500 although the password HAD changed, and the old
/// refresh tokens stayed alive.
///
/// The rule proven here, on a real PostgreSQL with the competing operation on its own connection (never a mock of the
/// lock): the change takes the session lock BEFORE its first write, writes the password and ends the sessions in ONE
/// transaction, and either both happen or neither does. A failure to get a lock in time answers 503
/// SESSION_LOCK_TIMEOUT with the password, the stamp and every refresh token exactly as they were.
/// </summary>
[Collection("AuthPostgres")]
public sealed class CredentialChangeSessionAtomicityPostgresTests : SessionFamilyPostgresTestBase
{
    private const string NewPassword = "N3w-Strong!Pass-9";
    private const string ResetPassword = "R3set-Strong!Pass-9";

    protected override Dictionary<string, string?> Settings => new()
    {
        ["Jwt:RefreshReuseGraceSeconds"] = "60",
        ["Jwt:MaxActiveSessions"] = "5",
    };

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

    private async Task<string> ResetTokenAsync()
    {
        await using var scope = App.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = (await users.FindByEmailAsync(Email))!;
        return await users.GeneratePasswordResetTokenAsync(user);
    }

    private async Task<HttpResponseMessage> ResetAsync(string token, string next = ResetPassword) =>
        await Client.PostAsJsonAsync("/api/auth/reset-password", new
        {
            email = Email,
            token = Uri.EscapeDataString(token),
            newPassword = next,
            confirmPassword = next
        });

    private Task<HttpResponseMessage> PostLoginAsync(string password) =>
        Client.PostAsJsonAsync("/api/auth/login", new { email = Email, password });

    private sealed record UserState(string PasswordHash, string SecurityStamp, int AccessFailedCount);

    private async Task<UserState> UserStateAsync()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            """SELECT "PasswordHash", "SecurityStamp", "AccessFailedCount" FROM "Users" WHERE "Id" = @u""", connection);
        command.Parameters.AddWithValue("u", UserId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new UserState(reader.GetString(0), reader.GetString(1), reader.GetInt32(2));
    }

    private static async Task ExecAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// THE F-1 invariant, read from the committed state and from the real endpoints: if the new password signs in, no
    /// refresh token that existed before the change may still be accepted. Returns whether the new password works.
    /// </summary>
    private async Task<bool> AssertNoNewPasswordWithOldSessionAsync(string newPassword, params string[] oldRefreshTokens)
    {
        using var withNew = await PostLoginAsync(newPassword);
        var newPasswordWorks = withNew.StatusCode == HttpStatusCode.OK;
        if (newPasswordWorks)
        {
            foreach (var old in oldRefreshTokens)
            {
                Assert.False(await IsLiveAsync(old), "the new password works but a refresh token from before the change is still live in the table");
                var answer = await RefreshAsync(old);
                Assert.True(answer.Status == HttpStatusCode.Unauthorized, $"the new password works and the old refresh token was still accepted ({(int)answer.Status})");
            }
        }

        return newPasswordWorks;
    }

    /// <summary>
    /// What a person does when a change answers "400 ConcurrencyFailure": another request of the same account (a sign-in
    /// recording its last-login time, a sign-out rotating the stamp) wrote the user row between the change reading and
    /// writing it, so the change was REFUSED WHOLE (nothing written, no session ended) and is simply sent again. That
    /// conflict exists independently of F-1 (finding F-9) and is never a half-applied change; the assertions after the
    /// retry are the ones that matter.
    /// </summary>
    private async Task<HttpResponseMessage> AppliedAsync(HttpResponseMessage first, string bearer, string current, string next)
    {
        if (first.StatusCode != HttpStatusCode.BadRequest) return first;
        var body = await first.Content.ReadAsStringAsync();
        Assert.Contains("ConcurrencyFailure", body);
        first.Dispose();

        // A concurrent sign-out rotated the stamp, so the access token the first attempt used is dead as well: sign in
        // again (this session is born after the refused change and is ended by the retry like every other one).
        var probe = await ChangePasswordAsync(bearer, current, next);
        if (probe.StatusCode != HttpStatusCode.Unauthorized) return probe;
        probe.Dispose();
        using var login = await PostLoginAsync(current);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return await ChangePasswordAsync((await Json(login)).GetProperty("accessToken").GetString()!, current, next);
    }

    private static async Task<IDisposable> HoldRowLockOnTokensAsync(Guid userId)
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        var transaction = await connection.BeginTransactionAsync();
        await using (var command = new NpgsqlCommand("""SELECT 1 FROM "RefreshTokens" WHERE "UserId" = @u FOR UPDATE""", connection, transaction))
        {
            command.Parameters.AddWithValue("u", userId);
            await command.ExecuteNonQueryAsync();
        }

        return new RowLock(connection, transaction);
    }

    private sealed class RowLock(NpgsqlConnection connection, NpgsqlTransaction transaction) : IDisposable
    {
        public void Dispose()
        {
            transaction.Rollback();
            transaction.Dispose();
            connection.Dispose();
        }
    }

    // ───────────────────────────── A: the session lock is not available ─────────────────────────────

    [Fact(DisplayName = "A: lock held past the lock timeout: change-password answers 503 SESSION_LOCK_TIMEOUT, the password, the stamp and every session are exactly as before")]
    public async Task A_LockTimeout_ChangesNothing()
    {
        var first = await LoginAsync();
        var second = await LoginAsync();
        var before = await UserStateAsync();
        var rowsBefore = await RowsAsync();

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        var clock = Stopwatch.StartNew();
        using var answer = await ChangePasswordAsync(first.Access);
        clock.Stop();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode);
        Assert.Equal("SESSION_LOCK_TIMEOUT", (await Json(answer)).GetProperty("code").GetString());
        Assert.InRange(clock.Elapsed.TotalSeconds, 2.5, 15);
        await holder.CommitAsync(); // release the lock (this transaction wrote nothing)

        Assert.Equal(before, await UserStateAsync());
        Assert.Equal(rowsBefore, await RowsAsync());
        Assert.False(await AssertNoNewPasswordWithOldSessionAsync(NewPassword, first.Refresh, second.Refresh)); // the new password was never set
        using var oldPassword = await PostLoginAsync(Password);
        Assert.Equal(HttpStatusCode.OK, oldPassword.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(first.Refresh)).Status); // nothing happened, so the session is still the person's own
    }

    [Fact(DisplayName = "A2: after the lock timeout the person can simply try again, and then the change and the end of every session happen together")]
    public async Task A2_RetryAfterTimeout_Succeeds()
    {
        var session = await LoginAsync();
        var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        using (var timedOut = await ChangePasswordAsync(session.Access))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, timedOut.StatusCode);
        }

        await holder.DisposeAsync();

        using var again = await ChangePasswordAsync(session.Access);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.True(await AssertNoNewPasswordWithOldSessionAsync(NewPassword, session.Refresh));
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(session.Refresh)).Status);
    }

    // ───────────────────────────── B: the lock is gone at the step that ends the sessions ─────────────────────────────

    [Fact(DisplayName = "B: a row lock on the refresh tokens makes the step that ends the sessions time out: the password change is rolled back with it (503), nothing is half done")]
    public async Task B_TimeoutWhileEndingTheSessions_RollsTheWholeChangeBack()
    {
        var session = await LoginAsync();
        var before = await UserStateAsync();
        var rowsBefore = await RowsAsync();

        using (await HoldRowLockOnTokensAsync(UserId))
        {
            var clock = Stopwatch.StartNew();
            using var answer = await ChangePasswordAsync(session.Access);
            clock.Stop();

            Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode);
            Assert.InRange(clock.Elapsed.TotalSeconds, 2.5, 15);
        }

        Assert.Equal(before, await UserStateAsync()); // PasswordHash, SecurityStamp, AccessFailedCount: all untouched
        Assert.Equal(rowsBefore, await RowsAsync());
        Assert.False(await AssertNoNewPasswordWithOldSessionAsync(NewPassword, session.Refresh));
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(session.Refresh)).Status);
    }

    [Fact(DisplayName = "B2: the same row lock during a password RESET: 503, the reset token is still unused, the password and the sessions are unchanged")]
    public async Task B2_ResetTimeoutWhileEndingTheSessions_RollsTheWholeResetBack()
    {
        var session = await LoginAsync();
        var token = await ResetTokenAsync();
        var before = await UserStateAsync();

        using (await HoldRowLockOnTokensAsync(UserId))
        {
            using var answer = await ResetAsync(token);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode);
        }

        Assert.Equal(before, await UserStateAsync());
        Assert.False(await AssertNoNewPasswordWithOldSessionAsync(ResetPassword, session.Refresh));
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(session.Refresh)).Status);

        using var retry = await ResetAsync(token); // the token was not burnt by the failed attempt
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
    }

    [Fact(DisplayName = "A3: lock held past the lock timeout during a password RESET: 503 and nothing changed")]
    public async Task A3_ResetLockTimeout_ChangesNothing()
    {
        var session = await LoginAsync();
        var token = await ResetTokenAsync();
        var before = await UserStateAsync();

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        using var answer = await ResetAsync(token);
        await holder.CommitAsync(); // release the lock (this transaction wrote nothing)

        Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode);
        Assert.Equal(before, await UserStateAsync());
        Assert.False(await AssertNoNewPasswordWithOldSessionAsync(ResetPassword, session.Refresh));
    }

    // ───────────────────────────── C: success ─────────────────────────────

    [Fact(DisplayName = "C: a successful change ends every family that existed before, answers 204, and a later sign-in with the new password is untouched")]
    public async Task C_Success_EndsEveryOldFamily_ButNotALaterOne()
    {
        var phone = await LoginAsync();
        var web = await LoginAsync();
        var rotated = await RefreshAsync(web.Refresh); // the family of `web` now has a rotated-away and a current token
        Assert.Equal(HttpStatusCode.OK, rotated.Status);

        using var answer = await ChangePasswordAsync(phone.Access);
        Assert.Equal(HttpStatusCode.NoContent, answer.StatusCode);

        Assert.Equal(0, await LiveCountAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(phone.Refresh)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(rotated.Session!.Refresh)).Status);
        var replay = await RefreshAsync(web.Refresh); // the rotated-away token, inside the grace window: must not resurrect the family
        Assert.Equal(HttpStatusCode.Unauthorized, replay.Status);

        using var later = await PostLoginAsync(NewPassword);
        Assert.Equal(HttpStatusCode.OK, later.StatusCode);
        var laterRefresh = RefreshCookie(later);
        Assert.Equal(1, await LiveCountAsync());
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(laterRefresh)).Status); // a newer session is never ended by an older change
    }

    [Fact(DisplayName = "C2: a wrong current password changes nothing, ends no session, and still counts as a failed attempt (the lock-out counter is committed)")]
    public async Task C2_WrongCurrentPassword_ChangesNothing_ButCountsTheAttempt()
    {
        var session = await LoginAsync();
        var before = await UserStateAsync();

        using var answer = await ChangePasswordAsync(session.Access, current: "Wrong!Password-1");
        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);

        var after = await UserStateAsync();
        Assert.Equal(before.PasswordHash, after.PasswordHash);
        Assert.Equal(before.AccessFailedCount + 1, after.AccessFailedCount);
        Assert.Equal(1, await LiveCountAsync());
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(session.Refresh)).Status);
    }

    // ───────────────────────────── D: concurrency, with the order decided by the test ─────────────────────────────

    [Fact(DisplayName = "D1: change-password and refresh both wait behind the lock: whichever runs first, no token from before the change and none the refresh issued survives")]
    public async Task D1_ChangeAndRefresh_NoSessionSurvives()
    {
        for (var round = 0; round < 4; round++)
        {
            var current = round % 2 == 0 ? Password : NewPassword;
            var next = round % 2 == 0 ? NewPassword : Password;
            using var seed = await PostLoginAsync(current);
            Assert.Equal(HttpStatusCode.OK, seed.StatusCode);
            var session = new Session((await Json(seed)).GetProperty("accessToken").GetString()!, RefreshCookie(seed));

            await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
            var change = ChangePasswordAsync(session.Access, current, next);
            var refresh = RefreshAsync(session.Refresh);
            await holder.WaitForWaiterAsync(ConnectionString, atLeast: 2);
            await holder.CommitAsync();
            using var changeAnswer = await change;
            var refreshAnswer = await refresh;

            Assert.True(changeAnswer.StatusCode == HttpStatusCode.NoContent, $"change answered {(int)changeAnswer.StatusCode}: {await changeAnswer.Content.ReadAsStringAsync()}");
            Assert.Equal(0, await LiveCountAsync()); // the refresh's new token (if it ran first) was ended by the change; if the change ran first the refresh found a dead token
            if (refreshAnswer.Status == HttpStatusCode.OK)
            {
                Assert.False(await IsLiveAsync(refreshAnswer.Session!.Refresh));
            }
            else
            {
                Assert.Equal(HttpStatusCode.Unauthorized, refreshAnswer.Status);
            }
        }
    }

    [Fact(DisplayName = "D2: change-password and a sign-in wait behind the lock: a session issued from the OLD password never survives, a session issued from the new one may")]
    public async Task D2_ChangeAndLogin_NoOldCredentialSession()
    {
        for (var round = 0; round < 2; round++) // the endpoint is rate limited to 5 changes an hour per user
        {
            var current = round % 2 == 0 ? Password : NewPassword;
            var next = round % 2 == 0 ? NewPassword : Password;
            using var seed = await PostLoginAsync(current);
            Assert.Equal(HttpStatusCode.OK, seed.StatusCode);
            var access = (await Json(seed)).GetProperty("accessToken").GetString()!;

            await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
            var change = ChangePasswordAsync(access, current, next);
            var login = PostLoginAsync(current); // signs in with the password the change is replacing
            await holder.WaitForWaiterAsync(ConnectionString, atLeast: 1);
            await holder.CommitAsync();
            using var changeAnswer = await AppliedAsync(await change, access, current, next);
            using var loginAnswer = await login;

            Assert.True(changeAnswer.StatusCode == HttpStatusCode.NoContent, $"change answered {(int)changeAnswer.StatusCode}: {await changeAnswer.Content.ReadAsStringAsync()}");
            Assert.Equal(0, await LiveCountAsync());
            if (loginAnswer.StatusCode == HttpStatusCode.OK)
            {
                Assert.False(await IsLiveAsync(RefreshCookie(loginAnswer)));
            }
            else
            {
                Assert.Equal(HttpStatusCode.Unauthorized, loginAnswer.StatusCode);
            }
        }
    }

    [Fact(DisplayName = "D3: change-password and a sign-out of the same session wait behind the lock: both end up applied, no live token, sign-out is not a failure")]
    public async Task D3_ChangeAndLogout_BothApplied()
    {
        var session = await LoginAsync();
        var other = await LoginAsync();

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        var change = ChangePasswordAsync(other.Access);
        var logout = LogoutAsync(session.Refresh, session.Access, new { RefreshToken = session.Refresh, ClearCookie = false });
        await holder.WaitForWaiterAsync(ConnectionString, atLeast: 2);
        await holder.CommitAsync();
        using var changeAnswer = await AppliedAsync(await change, other.Access, Password, NewPassword);
        using var logoutAnswer = await logout;

        Assert.True(changeAnswer.StatusCode == HttpStatusCode.NoContent, $"change answered {(int)changeAnswer.StatusCode}: {await changeAnswer.Content.ReadAsStringAsync()}");
        Assert.True(logoutAnswer.StatusCode is HttpStatusCode.OK or HttpStatusCode.NoContent, $"sign-out answered {(int)logoutAnswer.StatusCode}");
        Assert.Equal(0, await LiveCountAsync());
        Assert.True(await AssertNoNewPasswordWithOldSessionAsync(NewPassword, session.Refresh, other.Refresh));
    }

    [Fact(DisplayName = "D4: change-password and a password RESET wait behind the lock: whichever commits first, the other cannot leave an old session alive and the stored password is the last writer's")]
    public async Task D4_ChangeAndReset_NoSessionSurvives_PasswordIsOneOfTheTwo()
    {
        var session = await LoginAsync();
        var token = await ResetTokenAsync();

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        var change = ChangePasswordAsync(session.Access);
        var reset = ResetAsync(token);
        await holder.WaitForWaiterAsync(ConnectionString, atLeast: 2);
        await holder.CommitAsync();
        using var changeAnswer = await change;
        using var resetAnswer = await reset;

        // Either order is legal. What may never happen: a live session from before, or no usable password.
        Assert.True(changeAnswer.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.BadRequest, $"change answered {(int)changeAnswer.StatusCode}");
        Assert.True(resetAnswer.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadRequest, $"reset answered {(int)resetAnswer.StatusCode}");
        Assert.True(changeAnswer.StatusCode == HttpStatusCode.NoContent || resetAnswer.StatusCode == HttpStatusCode.OK, "neither credential change was applied");
        Assert.Equal(0, await LiveCountAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(session.Refresh)).Status);
        using var withNew = await PostLoginAsync(NewPassword);
        using var withReset = await PostLoginAsync(ResetPassword);
        Assert.True(withNew.StatusCode == HttpStatusCode.OK ^ withReset.StatusCode == HttpStatusCode.OK, "exactly one of the two passwords is the stored one");
    }

    [Fact(DisplayName = "D5: change-password and a sixth sign-in (session-limit eviction) wait behind the lock: no token from before the change survives")]
    public async Task D5_ChangeAndEviction_NoOldSessionSurvives()
    {
        var sessions = new List<Session>();
        for (var i = 0; i < 5; i++) sessions.Add(await LoginAsync()); // the default limit

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        var change = ChangePasswordAsync(sessions[4].Access);
        var sixth = PostLoginAsync(Password); // has to end the oldest session first
        await holder.WaitForWaiterAsync(ConnectionString, atLeast: 2);
        await holder.CommitAsync();
        using var changeAnswer = await AppliedAsync(await change, sessions[4].Access, Password, NewPassword);
        using var sixthAnswer = await sixth;

        Assert.True(changeAnswer.StatusCode == HttpStatusCode.NoContent, $"change answered {(int)changeAnswer.StatusCode}: {await changeAnswer.Content.ReadAsStringAsync()}");
        Assert.Equal(0, await LiveCountAsync());
        foreach (var session in sessions) Assert.False(await IsLiveAsync(session.Refresh));
        if (sixthAnswer.StatusCode == HttpStatusCode.OK) Assert.False(await IsLiveAsync(RefreshCookie(sixthAnswer)));
        else Assert.Equal(HttpStatusCode.Unauthorized, sixthAnswer.StatusCode);
    }

    // ───────────────────────────── E: a failure inside the change rolls everything back ─────────────────────────────

    [Fact(DisplayName = "E: a database error while the sessions are being ended rolls the password change back: hash, stamp, counters, tokens and FamilyId are all as before")]
    public async Task E_FailureWhileEndingTheSessions_LeavesNothingHalfApplied()
    {
        var first = await LoginAsync();
        var second = await LoginAsync();
        var before = await UserStateAsync();
        var rowsBefore = await RowsAsync();
        Assert.All(rowsBefore, row => Assert.NotNull(row.FamilyId));

        await ExecAsync($"""
            CREATE OR REPLACE FUNCTION fn_credential_change_atomicity_test() RETURNS trigger AS $$
            BEGIN RAISE EXCEPTION 'injected failure' USING ERRCODE = 'P0001'; END $$ LANGUAGE plpgsql;
            CREATE TRIGGER trg_credential_change_atomicity_test BEFORE UPDATE ON "RefreshTokens" FOR EACH ROW
              WHEN (OLD."UserId" = '{UserId}' AND NEW."IsRevoked" AND NOT OLD."IsRevoked") EXECUTE FUNCTION fn_credential_change_atomicity_test();
            """);
        try
        {
            using var answer = await ChangePasswordAsync(first.Access);
            Assert.True((int)answer.StatusCode >= 500, $"expected a generic server error, got {(int)answer.StatusCode}");
            Assert.NotEqual(HttpStatusCode.ServiceUnavailable, answer.StatusCode); // not a lock timeout: must not be reported as one
        }
        finally
        {
            await ExecAsync("""DROP TRIGGER IF EXISTS trg_credential_change_atomicity_test ON "RefreshTokens"; DROP FUNCTION IF EXISTS fn_credential_change_atomicity_test();""");
        }

        Assert.Equal(before, await UserStateAsync());
        Assert.Equal(rowsBefore, await RowsAsync());
        Assert.False(await AssertNoNewPasswordWithOldSessionAsync(NewPassword, first.Refresh, second.Refresh));
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(first.Refresh)).Status);
    }

    // ───────────────────────────── G: the lock comes before the first write ─────────────────────────────

    /// <summary>
    /// While the change is blocked on the account's session lock it must not have written anything yet: the user row is
    /// not locked by an uncommitted update (FOR UPDATE NOWAIT succeeds). A change that writes the password first and
    /// takes the lock later would hold the user row while it waits, which is the lock order that can deadlock against the
    /// sign-in, refresh and sign-out paths (they take the session lock first and the rows after).
    /// </summary>
    private async Task AssertUserRowIsNotLockedAsync()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("""SELECT 1 FROM "Users" WHERE "Id" = @u FOR UPDATE NOWAIT""", connection, transaction);
        command.Parameters.AddWithValue("u", UserId);
        try
        {
            await command.ExecuteScalarAsync();
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            Assert.Fail("the credential change had already written the user row while it was still waiting for the session lock (lock taken after the first write)");
        }
    }

    [Fact(DisplayName = "G1: change-password waits for the session lock BEFORE it writes anything (the user row is still free while it waits)")]
    public async Task G1_ChangePassword_TakesTheLockBeforeTheFirstWrite()
    {
        var session = await LoginAsync();
        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);

        var change = ChangePasswordAsync(session.Access);
        await holder.WaitForWaiterAsync(ConnectionString);
        await AssertUserRowIsNotLockedAsync();
        await holder.CommitAsync();

        using var answer = await change;
        Assert.Equal(HttpStatusCode.NoContent, answer.StatusCode);
        Assert.Equal(0, await LiveCountAsync());
    }

    [Fact(DisplayName = "G2: password reset waits for the session lock BEFORE it writes anything (the user row is still free while it waits)")]
    public async Task G2_ResetPassword_TakesTheLockBeforeTheFirstWrite()
    {
        var session = await LoginAsync();
        var token = await ResetTokenAsync();
        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);

        var reset = ResetAsync(token);
        await holder.WaitForWaiterAsync(ConnectionString);
        await AssertUserRowIsNotLockedAsync();
        await holder.CommitAsync();

        using var answer = await reset;
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal(0, await LiveCountAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(session.Refresh)).Status);
    }

    // ───────────────────────────── F: the lock is not held longer than the change needs ─────────────────────────────

    [Fact(DisplayName = "F: the account's session lock is not held after the request ends (success, wrong password, failure): a sign-in right after is not delayed")]
    public async Task F_TheLockIsReleasedWhenTheRequestEnds()
    {
        var session = await LoginAsync();
        using (var wrong = await ChangePasswordAsync(session.Access, current: "Wrong!Password-1"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        }

        var clock = Stopwatch.StartNew();
        using (var ok = await ChangePasswordAsync(session.Access))
        {
            Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        }

        using var login = await PostLoginAsync(NewPassword);
        clock.Stop();
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2.5), $"change + sign-in took {clock.Elapsed.TotalSeconds:F1} s: something held the lock");

        // And nobody is left holding it: another session can take it immediately.
        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        await holder.CommitAsync();
    }
}
