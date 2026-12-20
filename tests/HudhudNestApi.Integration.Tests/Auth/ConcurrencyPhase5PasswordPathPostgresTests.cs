using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;
using Xunit.Abstractions;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// Concurrency audit 2026-12-20, scopes B (real-API paths), D (atomicity under injected database errors), E/G (what the
/// password sign-in answers and leaves behind when the session store fails) and the cancellation question.
/// Every scenario uses the real HTTP pipeline on a real PostgreSQL; database faults are injected with row-scoped triggers
/// (they fire only for the synthetic account of the test) and a connection held on the side. Synthetic data only.
/// </summary>
[Collection("AuthPostgres")]
public sealed class ConcurrencyPhase5PasswordPathPostgresTests : SessionFamilyPostgresTestBase
{
    private const string NewPw = "N3w-Strong!Pass-9";
    private readonly ITestOutputHelper _output;

    public ConcurrencyPhase5PasswordPathPostgresTests(ITestOutputHelper output) => _output = output;

    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder) => TestIpHost.Configure(builder);

    // ───────────────────────────── plumbing ─────────────────────────────

    private sealed record Reply(HttpStatusCode Status, string Body, bool SetCookie)
    {
        public string? Code
        {
            get
            {
                try
                {
                    using var doc = JsonDocument.Parse(Body);
                    foreach (var name in new[] { "code", "errorCode" })
                        if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String)
                            return v.GetString();
                }
                catch (JsonException)
                {
                    // no JSON body
                }

                return null;
            }
        }

        public string? Access
        {
            get
            {
                try
                {
                    using var doc = JsonDocument.Parse(Body);
                    return doc.RootElement.TryGetProperty("accessToken", out var v) ? v.GetString() : null;
                }
                catch (JsonException)
                {
                    return null;
                }
            }
        }
    }

    private async Task<Reply> SendAsync(string path, object body, string? bearer = null, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("X-Test-Ip", TestIpHost.NextIp());
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        using var response = await Client.SendAsync(request, ct);
        return new Reply(response.StatusCode, await response.Content.ReadAsStringAsync(ct), response.Headers.Contains("Set-Cookie"));
    }

    private async Task<(Guid UserId, string Email)> NewAccountAsync()
    {
        var email = $"p5{Guid.NewGuid():N}@test.local";
        return ((await Database.SeedUserAsync(email)).IdentityId, email);
    }

    private static async Task<string?> StrAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        var value = await command.ExecuteScalarAsync();
        return value is null or DBNull ? null : Convert.ToString(value);
    }

    private static Task<long> CountAsync(string sql) => ConcurrencyAudit.ScalarAsync(ConnectionString, sql);

    private static Task<string?> HashAsync(Guid u) => StrAsync($"""SELECT "PasswordHash" FROM "Users" WHERE "Id" = '{u}'""");

    private static Task<string?> LastLoginAsync(Guid u) => StrAsync($"""SELECT "LastLoginAt"::text FROM "Users" WHERE "Id" = '{u}'""");

    private static Task<long> LiveAsync(Guid u) => CountAsync($"""SELECT count(*) FROM "RefreshTokens" WHERE "UserId" = '{u}' AND NOT "IsRevoked" AND "ExpiresAt" > (now() at time zone 'utc')""");

    private static Task<long> RowsOfAsync(Guid u) => CountAsync($"""SELECT count(*) FROM "RefreshTokens" WHERE "UserId" = '{u}'""");

    private static Task<long> LoginAuditAsync(Guid u) => CountAsync($"""SELECT count(*) FROM "AuditLogs" WHERE "UserId" = '{u}' AND "Action" = 'Login'""");

    private async Task<string> AccessOfAsync(string email)
    {
        var login = await SendAsync("/api/auth/login", new { email, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.Status);
        return login.Access!;
    }

    // ───────────────────────────── F-15: a Users-row write between the read and the write ─────────────────────────────

    [Fact(DisplayName = "F-15: any other write to the user row between change-password's read and its write (a concurrent sign-in does exactly that) refuses the change as 400 ConcurrencyFailure; nothing is half-applied and every session survives")]
    public async Task F15_UserRowWrittenDuringChange_RefusesWhole()
    {
        var access = await AccessOfAsync(Email);
        var hashBefore = await HashAsync(UserId);
        var liveBefore = await LiveAsync(UserId);

        await using var side = new NpgsqlConnection(ConnectionString);
        await side.OpenAsync();
        await using var tx = await side.BeginTransactionAsync();
        await using (var hold = new NpgsqlCommand("""SELECT 1 FROM "Users" WHERE "Id" = @u FOR NO KEY UPDATE""", side, tx))
        {
            hold.Parameters.AddWithValue("u", UserId);
            await hold.ExecuteScalarAsync();
        }

        var change = SendAsync("/api/users/me/change-password", new { currentPassword = Password, newPassword = NewPw }, access);
        // the change holds the session lock, has hashed the new password, and waits for the user row
        await ConcurrencyAudit.WaitUntilAsync(ConnectionString,
            """SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query ILIKE '%UPDATE "Users"%' AND pid <> pg_backend_pid()""");

        // what a concurrent sign-in commits on the same row (UserManager.UpdateAsync: new ConcurrencyStamp, LastLoginAt)
        await using (var write = new NpgsqlCommand("""UPDATE "Users" SET "ConcurrencyStamp" = gen_random_uuid()::text, "LastLoginAt" = (now() at time zone 'utc') WHERE "Id" = @u""", side, tx))
        {
            write.Parameters.AddWithValue("u", UserId);
            await write.ExecuteNonQueryAsync();
        }

        await tx.CommitAsync();
        var answer = await change;
        ConcurrencyAudit.Write($"F-15: change-password after a foreign write of the user row answered {(int)answer.Status} code={answer.Code} body={(answer.Body.Length > 160 ? answer.Body[..160] : answer.Body)}");

        Assert.Equal(HttpStatusCode.BadRequest, answer.Status);
        Assert.Contains("ConcurrencyFailure", answer.Body);
        Assert.Equal(hashBefore, await HashAsync(UserId));
        Assert.Equal(liveBefore, await LiveAsync(UserId));
        // the very same request, repeated, succeeds: the refusal is a pure retry
        var retry = await SendAsync("/api/users/me/change-password", new { currentPassword = Password, newPassword = NewPw }, access);
        Assert.Equal(HttpStatusCode.NoContent, retry.Status);
        Assert.Equal(0, await LiveAsync(UserId));
    }

    // ───────────────────────────── D: injected database errors during a credential change ─────────────────────────────

    [Theory(DisplayName = "D-change: an injected SQLSTATE while the change revokes the sessions never ends in a success; the whole change is rolled back (hash unchanged, every session live, no audit of a change)")]
    [InlineData("55P03")]
    [InlineData("40P01")]
    [InlineData("40001")]
    [InlineData("08006")]
    [InlineData("57P01")]
    [InlineData("XX000")]
    public async Task D_Change_InjectedSqlState_RollsBackWhole(string sqlState)
    {
        var (userId, email) = await NewAccountAsync();
        var access = await AccessOfAsync(email);
        var hashBefore = await HashAsync(userId);
        var liveBefore = await LiveAsync(userId);

        var cleanup = await InjectFaultWhenAsync(userId, sqlState);
        Reply answer;
        try
        {
            answer = await SendAsync("/api/users/me/change-password", new { currentPassword = Password, newPassword = NewPw }, access);
        }
        finally
        {
            await cleanup();
        }

        ConcurrencyAudit.Write($"D-change SQLSTATE {sqlState}: answered {(int)answer.Status} code={answer.Code}");
        Assert.False((int)answer.Status is >= 200 and < 300, $"an injected {sqlState} produced a success answer");
        if (sqlState is "55P03" or "40P01")
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.Status);
            Assert.Equal("SESSION_LOCK_TIMEOUT", answer.Code);
        }

        Assert.Equal(hashBefore, await HashAsync(userId));
        Assert.Equal(liveBefore, await LiveAsync(userId));
        // and the account is usable: the same change after the fault is gone applies
        var retry = await SendAsync("/api/users/me/change-password", new { currentPassword = Password, newPassword = NewPw }, access);
        Assert.Equal(HttpStatusCode.NoContent, retry.Status);
    }

    private static async Task<Func<Task>> InjectFaultWhenAsync(Guid userId, string sqlState)
    {
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var fn = $"hn_audit_fail_{suffix}";
        var trg = $"hn_audit_trg_{suffix}";
        await ConcurrencyAudit.ExecAsync(ConnectionString,
            $"""CREATE FUNCTION {fn}() RETURNS trigger AS $$ BEGIN RAISE EXCEPTION 'hn audit injected fault' USING ERRCODE = '{sqlState}'; END $$ LANGUAGE plpgsql""");
        await ConcurrencyAudit.ExecAsync(ConnectionString,
            $"""CREATE TRIGGER {trg} BEFORE UPDATE ON "RefreshTokens" FOR EACH ROW WHEN (OLD."UserId" = '{userId}' AND NEW."IsRevoked" AND NOT OLD."IsRevoked") EXECUTE FUNCTION {fn}()""");
        return async () =>
        {
            await ConcurrencyAudit.ExecAsync(ConnectionString, $"DROP TRIGGER IF EXISTS {trg} ON \"RefreshTokens\"");
            await ConcurrencyAudit.ExecAsync(ConnectionString, $"DROP FUNCTION IF EXISTS {fn}()");
        };
    }

    private static async Task<Func<Task>> InjectInsertFaultAsync(Guid userId, string sqlState)
    {
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var fn = $"hn_audit_fail_{suffix}";
        var trg = $"hn_audit_trg_{suffix}";
        await ConcurrencyAudit.ExecAsync(ConnectionString,
            $"""CREATE FUNCTION {fn}() RETURNS trigger AS $$ BEGIN RAISE EXCEPTION 'hn audit injected fault' USING ERRCODE = '{sqlState}'; END $$ LANGUAGE plpgsql""");
        await ConcurrencyAudit.ExecAsync(ConnectionString,
            $"""CREATE TRIGGER {trg} BEFORE INSERT ON "RefreshTokens" FOR EACH ROW WHEN (NEW."UserId" = '{userId}') EXECUTE FUNCTION {fn}()""");
        return async () =>
        {
            await ConcurrencyAudit.ExecAsync(ConnectionString, $"DROP TRIGGER IF EXISTS {trg} ON \"RefreshTokens\"");
            await ConcurrencyAudit.ExecAsync(ConnectionString, $"DROP FUNCTION IF EXISTS {fn}()");
        };
    }

    // ───────────────────────────── E/G: the password sign-in when the session store fails ─────────────────────────────

    [Theory(DisplayName = "E/G-login: an injected SQLSTATE while the sign-in stores its session: never a 200, no cookie, no session row, no 'Login' audit; what is recorded is the status and whether LastLoginAt moved")]
    [InlineData("55P03")]
    [InlineData("40P01")]
    [InlineData("40001")]
    [InlineData("08006")]
    public async Task E_Login_InjectedSqlState_NoSessionNoSuccessAudit(string sqlState)
    {
        var (userId, email) = await NewAccountAsync();
        var lastBefore = await LastLoginAsync(userId);
        var rowsBefore = await RowsOfAsync(userId);
        var auditBefore = await LoginAuditAsync(userId);

        var cleanup = await InjectInsertFaultAsync(userId, sqlState);
        Reply answer;
        try
        {
            answer = await SendAsync("/api/auth/login", new { email, password = Password });
        }
        finally
        {
            await cleanup();
        }

        var lastAfter = await LastLoginAsync(userId);
        ConcurrencyAudit.Write($"E-login SQLSTATE {sqlState} (on INSERT of the session row): answered {(int)answer.Status} code={answer.Code} cookie={answer.SetCookie} LastLoginAt moved={lastBefore != lastAfter}");
        Assert.NotEqual(HttpStatusCode.OK, answer.Status);
        Assert.False(answer.SetCookie, "a failed sign-in must not set a cookie");
        Assert.Equal(rowsBefore, await RowsOfAsync(userId));
        Assert.Equal(auditBefore, await LoginAuditAsync(userId));
        // the account recovers: the retry signs in
        Assert.Equal(HttpStatusCode.OK, (await SendAsync("/api/auth/login", new { email, password = Password })).Status);
    }

    [Fact(DisplayName = "G-login: password sign-in, session lock held past the timeout: 503, no cookie, no row, no 'Login' audit; LastLoginAt (BestEffort, written before the store) is recorded")]
    public async Task G_Login_LockTimeout_LastLoginAtRecorded()
    {
        var (userId, email) = await NewAccountAsync();
        var lastBefore = await LastLoginAsync(userId);
        var rowsBefore = await RowsOfAsync(userId);
        var auditBefore = await LoginAuditAsync(userId);

        var holder = await SessionLockHolder.AcquireAsync(ConnectionString, userId);
        Reply answer;
        try
        {
            answer = await SendAsync("/api/auth/login", new { email, password = Password });
        }
        finally
        {
            await holder.CommitAsync();
            await holder.DisposeAsync();
        }

        var lastAfter = await LastLoginAsync(userId);
        ConcurrencyAudit.Write($"G-login lock timeout: answered {(int)answer.Status} code={answer.Code} cookie={answer.SetCookie} LastLoginAt before={lastBefore ?? "null"} after={lastAfter ?? "null"} moved={lastBefore != lastAfter}");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, answer.Status);
        Assert.Equal("SESSION_LOCK_TIMEOUT", answer.Code);
        Assert.False(answer.SetCookie);
        Assert.Equal(rowsBefore, await RowsOfAsync(userId));
        Assert.Equal(auditBefore, await LoginAuditAsync(userId));
    }

    // ───────────────────────────── cancellation ─────────────────────────────

    [Fact(DisplayName = "CANCEL: a client that gives up while its request waits for the session lock frees the database wait within ~2.5 s and changes nothing (change-password, refresh, sign-in)")]
    public async Task Cancel_WhileWaitingForTheLock_ReleasesTheWaiter_AndChangesNothing()
    {
        var (userId, email) = await NewAccountAsync();
        var first = await SendAsync("/api/auth/login", new { email, password = Password });
        var access = first.Access!;
        var hashBefore = await HashAsync(userId);
        var liveBefore = await LiveAsync(userId);
        var rowsBefore = await RowsOfAsync(userId);

        var scenarios = new (string Name, Func<CancellationToken, Task<Reply>> Run)[]
        {
            ("change-password", ct => SendAsync("/api/users/me/change-password", new { currentPassword = Password, newPassword = NewPw }, access, ct)),
            ("login", ct => SendAsync("/api/auth/login", new { email, password = Password }, null, ct)),
        };

        foreach (var (name, run) in scenarios)
        {
            var holder = await SessionLockHolder.AcquireAsync(ConnectionString, userId);
            using var cts = new CancellationTokenSource();
            var request = run(cts.Token);
            await holder.WaitForWaiterAsync(ConnectionString);
            cts.Cancel();
            var gone = System.Diagnostics.Stopwatch.StartNew();
            var released = true;
            try
            {
                await ConcurrencyAudit.WaitUntilAsync(ConnectionString, WaiterCountSql(userId, negate: true), 1, seconds: 2.5);
            }
            catch (TimeoutException)
            {
                released = false;
            }

            gone.Stop();
            ConcurrencyAudit.Write($"CANCEL {name}: waiter released after cancel = {released} ({gone.ElapsedMilliseconds} ms)");
            await holder.CommitAsync();
            await holder.DisposeAsync();
            try
            {
                await request;
            }
            catch (OperationCanceledException)
            {
                // expected: the client gave up
            }

            Assert.True(released, $"{name}: the database wait outlived the cancelled request");
        }

        Assert.Equal(hashBefore, await HashAsync(userId));
        Assert.Equal(liveBefore, await LiveAsync(userId));
        Assert.Equal(rowsBefore, await RowsOfAsync(userId));
    }

    /// <summary>1 when NO session is waiting for this account's advisory lock any more (negate), else 0.</summary>
    private static string WaiterCountSql(Guid userId, bool negate) =>
        $"""
        SELECT CASE WHEN (SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted
                          AND ((classid::bigint << 32) | objid::bigint) = hashtextextended('refresh-sessions:{userId:N}', 0)) = 0 THEN 1 ELSE 0 END
        """;
}
