using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// A sign-in that cannot take the account's session lock within the 3 s lock timeout answers 503 SESSION_LOCK_TIMEOUT
/// instead of a generic 500, and leaves nothing behind: no token row, no cookie, no device binding, no "Login" audit
/// entry. Only the lock timeout (SQLSTATE 55P03) is mapped; every other database error keeps its old answer. The
/// sign-out contract (503 LOGOUT_NOT_CONFIRMED) is covered by LogoutContractMatrixPostgresTests and is untouched.
/// All tests run on a real PostgreSQL; the lock is held by another connection (SessionLockHolder), not simulated.
/// </summary>
[Collection("AuthPostgres")]
public sealed class LoginSessionLockTimeoutPostgresTests : SessionFamilyPostgresTestBase
{
    private Task<HttpResponseMessage> PostLoginAsync(string password = Password) =>
        Client.PostAsJsonAsync("/api/auth/login", new { email = Email, password });

    private static bool SetsAnyCookie(HttpResponseMessage response) => response.Headers.Contains("Set-Cookie");

    private static async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private Task<long> LoginAuditCountAsync() =>
        CountAsync($"""SELECT count(*) FROM "AuditLogs" WHERE "UserId" = '{UserId}' AND "Action" = 'Login'""");

    private static Task<long> DeviceTokenCountAsync() => CountAsync("""SELECT count(*) FROM "DeviceTokens" """);

    private static async Task ExecAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    [Fact(DisplayName = "Lock held longer than lock_timeout: login answers 503 SESSION_LOCK_TIMEOUT after about the lock timeout, not a 500")]
    public async Task HeldLock_LoginAnswers503_WithTheDocumentedCode()
    {
        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);

        var clock = Stopwatch.StartNew();
        using var response = await PostLoginAsync();
        clock.Stop();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await Json(response);
        Assert.Equal("SESSION_LOCK_TIMEOUT", body.GetProperty("errorCode").GetString());
        Assert.False(body.GetProperty("success").GetBoolean());
        Assert.Equal(503, body.GetProperty("statusCode").GetInt32());
        Assert.True(!body.TryGetProperty("accessToken", out var access) || access.ValueKind == JsonValueKind.Null);
        Assert.True(!body.TryGetProperty("refreshToken", out var refresh) || refresh.ValueKind == JsonValueKind.Null);
        Assert.InRange(clock.Elapsed.TotalSeconds, 2.5, 15); // waited for the lock timeout (3 s), and not forever
    }

    [Fact(DisplayName = "After the timeout: no refresh-token row, no Set-Cookie, no device binding, no Login audit entry, no live session")]
    public async Task HeldLock_LeavesNothingBehind()
    {
        var auditBefore = await LoginAuditCountAsync();
        var devicesBefore = await DeviceTokenCountAsync();
        var userBefore = await CountAsync($"""SELECT count(*) FROM "Users" WHERE "Id" = '{UserId}' AND "LockoutEnd" IS NULL""");

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        using var response = await PostLoginAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.False(SetsAnyCookie(response), "a sign-in that was not applied must not set any cookie");
        Assert.Empty(await RowsAsync());
        Assert.Equal(0, await LiveCountAsync());
        Assert.Equal(devicesBefore, await DeviceTokenCountAsync());
        Assert.Equal(auditBefore, await LoginAuditCountAsync());
        Assert.Equal(userBefore, await CountAsync($"""SELECT count(*) FROM "Users" WHERE "Id" = '{UserId}' AND "LockoutEnd" IS NULL"""));
    }

    [Fact(DisplayName = "The server never retries by itself: once the lock is free again nothing appears until the person signs in again, and then it works")]
    public async Task NoAutomaticRetry_ThenAnExplicitLoginSucceeds()
    {
        var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        using (var timedOut = await PostLoginAsync())
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, timedOut.StatusCode);
        }

        await holder.DisposeAsync(); // the lock is free now
        await Task.Delay(TimeSpan.FromSeconds(2));
        Assert.Empty(await RowsAsync()); // nobody retried on the person's behalf
        Assert.Equal(0, await LoginAuditCountAsync());

        using var again = await PostLoginAsync();
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.True(SetsAnyCookie(again));
        Assert.Single(await RowsAsync());
        Assert.Equal(1, await LoginAuditCountAsync());
    }

    [Fact(DisplayName = "A normal login (no contention) is unchanged: 200, one cookie, one live session, one Login audit entry")]
    public async Task NormalLogin_StillSucceeds()
    {
        using var response = await PostLoginAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(SetsAnyCookie(response));
        Assert.Equal(1, await LiveCountAsync());
        Assert.Equal(1, await LoginAuditCountAsync());
    }

    [Fact(DisplayName = "A wrong password never waits for the lock and never tries to issue a session: 401 at once while the lock is held")]
    public async Task WrongPassword_DoesNotWaitForTheLock()
    {
        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);

        var clock = Stopwatch.StartNew();
        using var response = await PostLoginAsync("Wrong!Password1");
        clock.Stop();

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2.5), $"answered after {clock.Elapsed.TotalSeconds:F1} s: it waited for the lock");
        Assert.False(SetsAnyCookie(response));
        Assert.Empty(await RowsAsync());
        Assert.Equal(0, await LoginAuditCountAsync());
    }

    [Theory(DisplayName = "Other database errors inside the sign-in transaction are NOT turned into SESSION_LOCK_TIMEOUT (generic error, nothing stored)")]
    [InlineData("P0001", "UPDATE")] // an ordinary error raised by the database while the session limit ends the oldest session (raw statement: reaches the repository as PostgresException)
    [InlineData("40001", "UPDATE")] // a serialization failure is not the lock timeout either (a deadlock, 40P01, is: see DeadlockInSignIn_IsMappedToTheLockTimeout)
    [InlineData("40001", "INSERT")]
    [InlineData("P0001", "INSERT")] // while the new token is stored (reaches the repository wrapped in DbUpdateException)
    public async Task OtherDatabaseErrors_AreNotMappedToTheLockTimeout(string sqlState, string operation)
    {
        // Five live sessions = the default limit, so the sixth sign-in has to end the oldest one first (an UPDATE).
        for (var i = 0; i < 5; i++)
        {
            using var seeded = await PostLoginAsync();
            Assert.Equal(HttpStatusCode.OK, seeded.StatusCode);
        }

        var liveBefore = await LiveCountAsync();
        var rowsBefore = (await RowsAsync()).Count;
        var auditBefore = await LoginAuditCountAsync();

        var trigger = "trg_login_lock_timeout_test";
        await ExecAsync($"""
            CREATE OR REPLACE FUNCTION fn_login_lock_timeout_test() RETURNS trigger AS $$
            BEGIN RAISE EXCEPTION 'injected failure' USING ERRCODE = '{sqlState}'; END $$ LANGUAGE plpgsql;
            CREATE TRIGGER {trigger} BEFORE {operation} ON "RefreshTokens" FOR EACH ROW
              WHEN ({(operation == "INSERT" ? "NEW" : "OLD")}."UserId" = '{UserId}') EXECUTE FUNCTION fn_login_lock_timeout_test();
            """);
        try
        {
            using var response = await PostLoginAsync();

            Assert.NotEqual(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.True((int)response.StatusCode >= 500, $"expected the old generic server error, got {(int)response.StatusCode}");
            var body = await Json(response);
            Assert.NotEqual("SESSION_LOCK_TIMEOUT", body.TryGetProperty("errorCode", out var code) ? code.GetString() : null);
            Assert.False(SetsAnyCookie(response));
            Assert.Equal(rowsBefore, (await RowsAsync()).Count);
            Assert.Equal(liveBefore, await LiveCountAsync());
            Assert.Equal(auditBefore, await LoginAuditCountAsync());
        }
        finally
        {
            await ExecAsync($"""DROP TRIGGER IF EXISTS {trigger} ON "RefreshTokens"; DROP FUNCTION IF EXISTS fn_login_lock_timeout_test();""");
        }
    }

    [Theory(DisplayName = "F-12: a deadlock (40P01) while the sign-in ends the oldest session or stores its token, raw or wrapped by Entity Framework, answers 503 SESSION_LOCK_TIMEOUT like the lock timeout; nothing stored, and the retry succeeds")]
    [InlineData("UPDATE")] // reaches the repository as a bare PostgresException
    [InlineData("INSERT")] // reaches the repository wrapped in DbUpdateException
    public async Task DeadlockInSignIn_IsMappedToTheLockTimeout(string operation)
    {
        // This replaces the former row ("40P01", "UPDATE") of OtherDatabaseErrors_AreNotMappedToTheLockTimeout, which pinned
        // the deadlock as a generic 500 (finding F-12). Everything that test asserted about side effects is asserted here too.
        for (var i = 0; i < 5; i++)
        {
            using var seeded = await PostLoginAsync();
            Assert.Equal(HttpStatusCode.OK, seeded.StatusCode);
        }

        var liveBefore = await LiveCountAsync();
        var rowsBefore = (await RowsAsync()).Count;
        var auditBefore = await LoginAuditCountAsync();

        var trigger = "trg_login_deadlock_test";
        await ExecAsync($"""
            CREATE OR REPLACE FUNCTION fn_login_deadlock_test() RETURNS trigger AS $$
            BEGIN RAISE EXCEPTION 'injected deadlock' USING ERRCODE = '40P01'; END $$ LANGUAGE plpgsql;
            CREATE TRIGGER {trigger} BEFORE {operation} ON "RefreshTokens" FOR EACH ROW
              WHEN ({(operation == "INSERT" ? "NEW" : "OLD")}."UserId" = '{UserId}') EXECUTE FUNCTION fn_login_deadlock_test();
            """);
        try
        {
            using var response = await PostLoginAsync();

            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
            Assert.Equal("SESSION_LOCK_TIMEOUT", (await Json(response)).GetProperty("errorCode").GetString());
            Assert.False(SetsAnyCookie(response));
            Assert.Equal(rowsBefore, (await RowsAsync()).Count);
            Assert.Equal(liveBefore, await LiveCountAsync());
            Assert.Equal(auditBefore, await LoginAuditCountAsync());
        }
        finally
        {
            await ExecAsync($"""DROP TRIGGER IF EXISTS {trigger} ON "RefreshTokens"; DROP FUNCTION IF EXISTS fn_login_deadlock_test();""");
        }

        // the condition is gone: the same request now signs in
        using var retry = await PostLoginAsync();
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.True(SetsAnyCookie(retry));
    }

    [Fact(DisplayName = "The logout contract is unchanged: a held lock still gives 503 LOGOUT_NOT_CONFIRMED (not SESSION_LOCK_TIMEOUT) and no Set-Cookie")]
    public async Task Logout_StillAnswersLogoutNotConfirmed()
    {
        var session = await LoginAsync();

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, UserId);
        using var response = await LogoutAsync(session.Refresh, session.Access, new { RefreshToken = session.Refresh, ClearCookie = false });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("LOGOUT_NOT_CONFIRMED", (await Json(response)).GetProperty("code").GetString());
        Assert.False(SetsAnyCookie(response));
    }
}
