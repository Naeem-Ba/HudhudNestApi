using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using HudhudNestApi.Infrastructure.Identity.Entities;
using Xunit;
using Xunit.Abstractions;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// Independent adversarial review of F-1 (CredentialChangeSessionAtomicityPostgresTests is the author's own suite). Three
/// gaps in that suite are closed here, all on a real PostgreSQL with the competing operation on its own connection:
///
/// 1. ORDER. The D1–D5 tests start the change and the competing operation back to back, so which of them reaches the lock
///    first is left to the scheduler and a run may only ever exercise one of the two orders. Here the order is decided by
///    the test: the first operation is started, the test waits (a condition on pg_locks, not a delay) until it is queued on
///    the account's session lock, only then the second is started, and the lock is released. PostgreSQL grants a queued
///    advisory lock in arrival order, and every case asserts an outcome that can only be true for ITS order.
/// 2. A lock timeout that is not raised by the advisory lock itself but by a ROW lock the change waits for (Entity
///    Framework wraps that one in a DbUpdateException), and a connection that dies in the middle of the transaction.
/// 3. The lock order against a path that holds the user row first (the sign-in that links a social account to an existing
///    account updates the user row and only then asks for the session lock): a deterministic deadlock, resolved by
///    PostgreSQL, with the invariant checked in both possible outcomes.
/// </summary>
[Collection("AuthPostgres")]
public sealed class CredentialChangeAdversarialPostgresTests : SessionFamilyPostgresTestBase
{
    private const string NewPassword = "N3w-Strong!Pass-9";
    private const string OtherPassword = "0ther-Strong!Pass-9";
    private const string ResetPassword = "R3set-Strong!Pass-9";
    private readonly ITestOutputHelper _output;

    public CredentialChangeAdversarialPostgresTests(ITestOutputHelper output) => _output = output;

    protected override Dictionary<string, string?> Settings => new()
    {
        ["Jwt:RefreshReuseGraceSeconds"] = "60",
        ["Jwt:MaxActiveSessions"] = "5",
    };

    // ───────────────────────────── helpers ─────────────────────────────

    private async Task<HttpResponseMessage> ChangePasswordAsync(string bearer, string current, string next)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/users/me/change-password")
        {
            Content = JsonContent.Create(new { currentPassword = current, newPassword = next })
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await Client.SendAsync(request);
    }

    private Task<HttpResponseMessage> PostLoginAsync(string password) =>
        Client.PostAsJsonAsync("/api/auth/login", new { email = Email, password });

    private async Task<string> ResetTokenAsync()
    {
        await using var scope = App.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await users.GeneratePasswordResetTokenAsync((await users.FindByEmailAsync(Email))!);
    }

    private Task<HttpResponseMessage> ResetAsync(string token, string next) =>
        Client.PostAsJsonAsync("/api/auth/reset-password", new
        {
            email = Email,
            token = Uri.EscapeDataString(token),
            newPassword = next,
            confirmPassword = next
        });

    private static async Task<long> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private async Task<string> PasswordHashAsync()
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""SELECT "PasswordHash" FROM "Users" WHERE "Id" = @u""", connection);
        command.Parameters.AddWithValue("u", UserId);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>
    /// Starts <paramref name="first"/>, waits until it is queued on the account's session lock, starts
    /// <paramref name="second"/>, waits until both are queued, releases the lock. The queue is first come, first served.
    /// </summary>
    private async Task<(T1 First, T2 Second)> InOrderAsync<T1, T2>(Func<Task<T1>> first, Func<Task<T2>> second)
    {
        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        var t1 = first();
        await holder.WaitForWaiterAsync(ConnectionString, atLeast: 1);
        var t2 = second();
        await holder.WaitForWaiterAsync(ConnectionString, atLeast: 2);
        await holder.CommitAsync();
        return (await t1, await t2);
    }

    private async Task AssertEveryOldTokenIsDeadAsync(params string[] oldRefreshTokens)
    {
        Assert.Equal(0, await LiveCountAsync());
        foreach (var old in oldRefreshTokens)
        {
            Assert.False(await IsLiveAsync(old), "a refresh token from before the change is still live in the table");
            Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(old)).Status);
        }
    }

    private async Task<bool> PasswordWorksAsync(string password)
    {
        using var response = await PostLoginAsync(password);
        return response.StatusCode == HttpStatusCode.OK;
    }

    // ───────────────────────────── 1. both orders, decided by the test ─────────────────────────────

    [Theory(DisplayName = "ORDER refresh x change-password: refresh queued first / change queued first, each with its own outcome and the same final state")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Order_RefreshAndChange(bool refreshFirst)
    {
        var session = await LoginAsync();
        Task<RefreshOutcome> Refresh() => RefreshAsync(session.Refresh);
        Task<HttpResponseMessage> Change() => ChangePasswordAsync(session.Access, Password, NewPassword);

        RefreshOutcome refresh;
        HttpResponseMessage change;
        if (refreshFirst) (refresh, change) = await InOrderAsync(Refresh, Change);
        else (change, refresh) = await InOrderAsync(Change, Refresh);

        using (change)
        {
            Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
        }

        if (refreshFirst)
        {
            Assert.Equal(HttpStatusCode.OK, refresh.Status); // it rotated first ...
            await AssertEveryOldTokenIsDeadAsync(session.Refresh, refresh.Session!.Refresh); // ... and the change ended the new token too
        }
        else
        {
            Assert.Equal(HttpStatusCode.Unauthorized, refresh.Status); // the change ended the session before the refresh read it
            await AssertEveryOldTokenIsDeadAsync(session.Refresh);
        }

        Assert.True(await PasswordWorksAsync(NewPassword));
        Assert.False(await PasswordWorksAsync(Password));
    }

    [Theory(DisplayName = "ORDER sign-in with the OLD password x change-password: the session issued from the old credentials never survives, in either order")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Order_LoginWithOldPasswordAndChange(bool loginFirst)
    {
        var session = await LoginAsync();
        Task<HttpResponseMessage> Login() => PostLoginAsync(Password);
        Task<HttpResponseMessage> Change() => ChangePasswordAsync(session.Access, Password, NewPassword);

        HttpResponseMessage login;
        HttpResponseMessage change;
        if (loginFirst) (login, change) = await InOrderAsync(Login, Change);
        else (change, login) = await InOrderAsync(Change, Login);

        using (login)
        using (change)
        {
            Assert.True(change.StatusCode == HttpStatusCode.NoContent, $"change answered {(int)change.StatusCode}: {await change.Content.ReadAsStringAsync()}");
            if (loginFirst)
            {
                Assert.Equal(HttpStatusCode.OK, login.StatusCode); // it stored its session first
                Assert.False(await IsLiveAsync(RefreshCookie(login)), "the change did not end the session the sign-in had just stored");
            }
            else
            {
                // The password had been verified before the lock; the change committed first, so the store is refused (R-02g gate).
                Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
                Assert.False(login.Headers.Contains("Set-Cookie"));
            }
        }

        await AssertEveryOldTokenIsDeadAsync(session.Refresh);
        Assert.True(await PasswordWorksAsync(NewPassword));
    }

    [Theory(DisplayName = "ORDER sign-out x change-password: both end up applied in either order (the one legal conflict is refused whole and retried), no live token, the sign-out is not an error")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Order_LogoutAndChange(bool logoutFirst)
    {
        var signedOut = await LoginAsync();
        var changer = await LoginAsync();
        var hashBefore = await PasswordHashAsync();
        Task<HttpResponseMessage> Logout() => LogoutAsync(signedOut.Refresh, signedOut.Access, new { RefreshToken = signedOut.Refresh, ClearCookie = false });
        Task<HttpResponseMessage> Change() => ChangePasswordAsync(changer.Access, Password, NewPassword);

        HttpResponseMessage logout;
        HttpResponseMessage change;
        if (logoutFirst) (logout, change) = await InOrderAsync(Logout, Change);
        else (change, logout) = await InOrderAsync(Change, Logout);

        using (logout)
        using (change)
        {
            Assert.True(logout.StatusCode is HttpStatusCode.OK or HttpStatusCode.NoContent, $"sign-out answered {(int)logout.StatusCode}");
            if (change.StatusCode == HttpStatusCode.BadRequest)
            {
                // The one legal conflict: the sign-out rotates the security stamp (a write to the user row) AFTER it has
                // released the session lock, so it can land between the change's read and its write. The optimistic
                // concurrency token then refuses the change WHOLE (finding F-9): nothing was written, nothing ended.
                Assert.True(logoutFirst, "the change queued first read the user after the lock; a conflict is only possible with the sign-out's late stamp write");
                Assert.Contains("ConcurrencyFailure", await change.Content.ReadAsStringAsync());
                Assert.Equal(hashBefore, await PasswordHashAsync());
                using var login = await PostLoginAsync(Password);
                Assert.Equal(HttpStatusCode.OK, login.StatusCode);
                using var retry = await ChangePasswordAsync((await Json(login)).GetProperty("accessToken").GetString()!, Password, NewPassword);
                Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode);
            }
            else
            {
                Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
            }
        }

        await AssertEveryOldTokenIsDeadAsync(signedOut.Refresh, changer.Refresh);
        Assert.True(await PasswordWorksAsync(NewPassword));
    }

    [Theory(DisplayName = "ORDER session-limit eviction (sixth sign-in) x change-password: no token from before the change survives, in either order")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Order_EvictionAndChange(bool sixthFirst)
    {
        var sessions = new List<Session>();
        for (var i = 0; i < 5; i++) sessions.Add(await LoginAsync());
        Task<HttpResponseMessage> Sixth() => PostLoginAsync(Password);
        Task<HttpResponseMessage> Change() => ChangePasswordAsync(sessions[4].Access, Password, NewPassword);

        HttpResponseMessage sixth;
        HttpResponseMessage change;
        if (sixthFirst) (sixth, change) = await InOrderAsync(Sixth, Change);
        else (change, sixth) = await InOrderAsync(Change, Sixth);

        using (sixth)
        using (change)
        {
            Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
            if (sixthFirst) Assert.Equal(HttpStatusCode.OK, sixth.StatusCode);
            else Assert.Equal(HttpStatusCode.Unauthorized, sixth.StatusCode);
        }

        await AssertEveryOldTokenIsDeadAsync(sessions.Select(s => s.Refresh).ToArray());
        Assert.True(await PasswordWorksAsync(NewPassword));
    }

    [Theory(DisplayName = "ORDER e-mail password reset x change-password: the first to commit wins, the second is refused, nothing old survives")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Order_ResetAndChange(bool resetFirst)
    {
        var session = await LoginAsync();
        var token = await ResetTokenAsync();
        Task<HttpResponseMessage> Reset() => ResetAsync(token, ResetPassword);
        Task<HttpResponseMessage> Change() => ChangePasswordAsync(session.Access, Password, NewPassword);

        HttpResponseMessage reset;
        HttpResponseMessage change;
        if (resetFirst) (reset, change) = await InOrderAsync(Reset, Change);
        else (change, reset) = await InOrderAsync(Change, Reset);

        using (reset)
        using (change)
        {
            if (resetFirst)
            {
                Assert.Equal(HttpStatusCode.OK, reset.StatusCode);
                Assert.Equal(HttpStatusCode.BadRequest, change.StatusCode); // the current password it was given is no longer the password
            }
            else
            {
                Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);
                Assert.Equal(HttpStatusCode.BadRequest, reset.StatusCode); // the change rotated the stamp the reset token was made for
            }
        }

        await AssertEveryOldTokenIsDeadAsync(session.Refresh);
        var winner = resetFirst ? ResetPassword : NewPassword;
        var loser = resetFirst ? NewPassword : ResetPassword;
        Assert.True(await PasswordWorksAsync(winner));
        Assert.False(await PasswordWorksAsync(loser));
    }

    [Fact(DisplayName = "ORDER change-password x change-password (same current password): the first applies, the second is refused, only the first's password works, nothing old survives")]
    public async Task Order_ChangeAndChange()
    {
        var a = await LoginAsync();
        var b = await LoginAsync();
        var (first, second) = await InOrderAsync(
            () => ChangePasswordAsync(a.Access, Password, NewPassword),
            () => ChangePasswordAsync(b.Access, Password, OtherPassword));

        using (first)
        using (second)
        {
            Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        }

        await AssertEveryOldTokenIsDeadAsync(a.Refresh, b.Refresh);
        Assert.True(await PasswordWorksAsync(NewPassword));
        Assert.False(await PasswordWorksAsync(OtherPassword));
        Assert.False(await PasswordWorksAsync(Password));
    }

    // ───────────────────────────── 2. a row lock (wrapped error) and a dying connection ─────────────────────────────

    private static async Task<(NpgsqlConnection Connection, NpgsqlTransaction Transaction)> HoldAsync(string sql, Guid userId)
    {
        var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("u", userId);
        await command.ExecuteNonQueryAsync();
        return (connection, transaction);
    }

    private static async Task ReleaseAsync((NpgsqlConnection Connection, NpgsqlTransaction Transaction) held)
    {
        await held.Transaction.RollbackAsync();
        await held.Transaction.DisposeAsync();
        await held.Connection.DisposeAsync();
    }

    [Fact(DisplayName = "H1: the USER ROW is locked by another transaction (the 55P03 then arrives wrapped in a DbUpdateException): change-password answers 503, nothing changed, the sessions live")]
    public async Task H1_UserRowLockTimeout_IsAlso503_AndChangesNothing()
    {
        var session = await LoginAsync();
        var hashBefore = await PasswordHashAsync();
        var rowsBefore = await RowsAsync();

        var held = await HoldAsync("""SELECT 1 FROM "Users" WHERE "Id" = @u FOR UPDATE""", UserId);
        HttpResponseMessage answer;
        var clock = Stopwatch.StartNew();
        try
        {
            answer = await ChangePasswordAsync(session.Access, Password, NewPassword);
        }
        finally
        {
            clock.Stop();
            await ReleaseAsync(held);
        }

        using (answer)
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode);
            Assert.InRange(clock.Elapsed.TotalSeconds, 2.5, 15);
        }

        Assert.Equal(hashBefore, await PasswordHashAsync());
        Assert.Equal(rowsBefore, await RowsAsync());
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(session.Refresh)).Status);
        Assert.True(await PasswordWorksAsync(Password));
    }

    [Fact(DisplayName = "H2: the USER ROW is locked by another transaction during a password RESET: 503, the reset token is unused, nothing changed")]
    public async Task H2_UserRowLockTimeout_DuringReset_IsAlso503()
    {
        var session = await LoginAsync();
        var token = await ResetTokenAsync();
        var hashBefore = await PasswordHashAsync();

        var held = await HoldAsync("""SELECT 1 FROM "Users" WHERE "Id" = @u FOR UPDATE""", UserId);
        HttpResponseMessage answer;
        try
        {
            answer = await ResetAsync(token, ResetPassword);
        }
        finally
        {
            await ReleaseAsync(held);
        }

        using (answer)
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode);
        }

        Assert.Equal(hashBefore, await PasswordHashAsync());
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(session.Refresh)).Status);
        using var retry = await ResetAsync(token, ResetPassword); // the token was not burnt
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(0, await LiveCountAsync());
    }

    [Fact(DisplayName = "K1: the connection is killed (pg_terminate_backend) while the change waits to end the sessions: never a success, nothing changed, nothing left locked")]
    public async Task K1_ConnectionDiesInTheMiddleOfTheTransaction_NothingIsHalfApplied()
    {
        var session = await LoginAsync();
        var hashBefore = await PasswordHashAsync();
        var rowsBefore = await RowsAsync();

        var held = await HoldAsync("""SELECT 1 FROM "RefreshTokens" WHERE "UserId" = @u FOR UPDATE""", UserId);
        Task<HttpResponseMessage> change;
        try
        {
            change = ChangePasswordAsync(session.Access, Password, NewPassword);

            // The condition, not a delay: the change's backend is blocked on the token rows, i.e. AFTER it wrote the new
            // password inside its still open transaction.
            var killed = false;
            await using var admin = new NpgsqlConnection(ConnectionString);
            await admin.OpenAsync();
            var deadline = DateTime.UtcNow.AddSeconds(2.5); // lock_timeout would end the wait at 3 s
            while (!killed && DateTime.UtcNow < deadline)
            {
                await using var kill = new NpgsqlCommand(
                    """
                    SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity
                    WHERE wait_event_type = 'Lock' AND query ILIKE '%UPDATE "RefreshTokens"%' AND pid <> pg_backend_pid()
                    """, admin);
                killed = Convert.ToInt64(await kill.ExecuteScalarAsync()) > 0;
                if (!killed) await Task.Yield();
            }

            Assert.True(killed, "the change never reached the step that waits for the token rows");
        }
        finally
        {
            // released after the answer is known, so the kill (not the lock timeout) is what ended the request
        }

        using var answer = await change;
        await ReleaseAsync(held);

        Assert.True((int)answer.StatusCode >= 500, $"a request whose connection died answered {(int)answer.StatusCode}");
        Assert.Equal(hashBefore, await PasswordHashAsync());
        Assert.Equal(rowsBefore, await RowsAsync());
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(session.Refresh)).Status);
        Assert.True(await PasswordWorksAsync(Password));
        // nothing is left holding the account's session lock
        using var again = await ChangePasswordAsync((await LoginAsync()).Access, Password, NewPassword);
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Equal(0, await LiveCountAsync());
    }

    // ───────────────────────────── 3. lock inversion: the user row first, the session lock second ─────────────────────────────

    [Fact(DisplayName = "X1: a transaction that holds the USER ROW and then asks for the session lock (what linking a social account to an existing account does) deadlocks with a change that holds the lock and wants the row: PostgreSQL resolves it and F-1's invariant holds in both outcomes")]
    public async Task X1_UserRowThenSessionLock_VersusChange_ResolvesSafely()
    {
        var session = await LoginAsync();
        var hashBefore = await PasswordHashAsync();

        // The other path: its first write to the user row (no value change, no concurrency-stamp change).
        var held = await HoldAsync("""UPDATE "Users" SET "UpdatedAt" = "UpdatedAt" WHERE "Id" = @u""", UserId);
        var change = ChangePasswordAsync(session.Access, Password, NewPassword);

        // The change holds the session lock and is blocked on the user row.
        await WaitUntilAsync("""
            SELECT count(*) FROM pg_stat_activity
            WHERE wait_event_type = 'Lock' AND query ILIKE '%UPDATE "Users"%' AND pid <> pg_backend_pid()
            """);

        var clock = Stopwatch.StartNew();
        string? otherSide = null;
        try
        {
            // The other path now asks for the session lock: it is held by the change, which waits for our row => deadlock.
            await using var command = new NpgsqlCommand(
                "SELECT pg_advisory_xact_lock(hashtextextended(@k, 0))", held.Connection, held.Transaction);
            command.Parameters.AddWithValue("k", "refresh-sessions:" + UserId.ToString("N"));
            await command.ExecuteNonQueryAsync();
            otherSide = "got the lock (the change was the victim)";
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.DeadlockDetected)
        {
            otherSide = "was the deadlock victim (40P01)";
        }
        finally
        {
            try { await ReleaseAsync(held); } catch (Exception) { /* the victim's transaction is already aborted */ }
        }

        using var answer = await change;
        clock.Stop();
        _output.WriteLine($"X1: the competing user-row-first transaction {otherSide}; change-password answered {(int)answer.StatusCode} after {clock.Elapsed.TotalSeconds:F1}s since the deadlock was provoked");
        Assert.True(clock.Elapsed.TotalSeconds < 10, "the deadlock was not resolved promptly");

        if (answer.StatusCode == HttpStatusCode.NoContent)
        {
            // the change won: applied whole
            Assert.NotEqual(hashBefore, await PasswordHashAsync());
            Assert.Equal(0, await LiveCountAsync());
            Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(session.Refresh)).Status);
        }
        else
        {
            // the change was the victim: refused whole, as a lock failure
            Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.StatusCode);
            Assert.Equal(hashBefore, await PasswordHashAsync());
            Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(session.Refresh)).Status);
        }
    }

    private static async Task WaitUntilAsync(string countSql)
    {
        var deadline = DateTime.UtcNow.AddSeconds(2.5);
        while (DateTime.UtcNow < deadline)
        {
            if (await ScalarAsync(countSql) > 0) return;
            await Task.Yield();
        }

        throw new TimeoutException("the awaited database condition never became true");
    }
}
