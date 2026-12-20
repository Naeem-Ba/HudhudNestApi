using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Infrastructure.Identity.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using Xunit;
using Xunit.Abstractions;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// Concurrency audit 2026-12-20, scope A. Every scenario starts its operations TOGETHER (a barrier, not one request
/// after the other), repeats for several rounds on a fresh synthetic account per round, records whether the executions
/// really overlapped and in which order they finished, and then audits the committed state: no refresh token is live
/// that was never handed to a client (an orphan), no token handed to a client is missing from the table (a phantom
/// success), and the scenario's own invariant holds. Real PostgreSQL, the whole HTTP pipeline, no mocks.
/// </summary>
[Collection("AuthPostgres")]
public sealed class ConcurrentSessionAuditPostgresTests : SessionFamilyPostgresTestBase
{
    private const int Rounds = 6;
    private const string NewPw = "N3w-Strong!Pass-9";
    private const string OtherPw = "0ther-Strong!Pass-9";
    private const string ResetPw = "R3set-Strong!Pass-9";
    private readonly ITestOutputHelper _output;

    public ConcurrentSessionAuditPostgresTests(ITestOutputHelper output) => _output = output;

    protected override Dictionary<string, string?> Settings => new()
    {
        ["Jwt:RefreshReuseGraceSeconds"] = "60",
        ["Jwt:MaxActiveSessions"] = "5",
    };

    /// <summary>
    /// The per-address rate limiters (login 10/min, refresh 20/5 min, reset 3/h) are a separate control and would turn the
    /// concurrency scenarios into 429s. The test host therefore takes the caller address from an X-Test-Ip header so each
    /// request has its own bucket. Rate limiting is NOT what this class tests (it has its own tests).
    /// </summary>
    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder) =>
        builder.ConfigureServices(s => s.AddTransient<Microsoft.AspNetCore.Hosting.IStartupFilter, TestIpStartupFilter>());

    private sealed class TestIpStartupFilter : Microsoft.AspNetCore.Hosting.IStartupFilter
    {
        public Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> Configure(Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> next) => app =>
        {
            Microsoft.AspNetCore.Builder.UseExtensions.Use(app, async (context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue("X-Test-Ip", out var ip) && IPAddress.TryParse(ip.ToString(), out var parsed))
                    context.Connection.RemoteIpAddress = parsed;
                await nextMiddleware();
            });
            next(app);
        };
    }

    private static int _ipCounter = 1000;

    private static string NextIp()
    {
        var n = Interlocked.Increment(ref _ipCounter);
        return $"10.{(n >> 16) & 255}.{(n >> 8) & 255}.{n & 255}";
    }

    // ───────────────────────────── plumbing ─────────────────────────────

    private sealed record Acct(string Email, Guid UserId);

    private sealed record Sess(string Access, string Refresh);

    private async Task<Acct> NewAcctAsync()
    {
        var email = $"ca{Guid.NewGuid():N}@test.local";
        return new Acct(email, (await Database.SeedUserAsync(email)).IdentityId);
    }

    private async Task<OpResult> SendAsync(string name, Func<HttpRequestMessage> make)
    {
        var start = Stopwatch.GetTimestamp();
        var request = make();
        request.Headers.TryAddWithoutValidation("X-Test-Ip", NextIp());
        using var response = await Client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        var end = Stopwatch.GetTimestamp();
        string? refresh = null;
        if (response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            var cookie = cookies.FirstOrDefault(c => c.StartsWith("refresh_token=", StringComparison.Ordinal));
            // A refused request that clears the cookie sends "refresh_token=; expires=1970...": that is no token handed to the
            // client. (Read as "" it made a lost race look like a PHANTOM token: the A2/A4 flake that also happens on
            // fabbf88a, found in the controlled remediation of 2026-12-20.)
            var value = cookie is null ? string.Empty : Uri.UnescapeDataString(cookie.Split(';')[0]["refresh_token=".Length..]);
            if (value.Length > 0) refresh = value;
        }

        string? access = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("accessToken", out var a) && a.ValueKind == JsonValueKind.String)
                access = a.GetString();
        }
        catch (JsonException)
        {
            // no JSON body
        }

        return new OpResult(name, response.StatusCode, refresh, access, body, start, end);
    }

    private static HttpRequestMessage Post(string path, object body, string? bearer = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return request;
    }

    private Func<Task<OpResult>> Refresh(string refresh) => () => SendAsync("refresh", () => Post("/api/auth/refresh", new { RefreshToken = refresh }));
    private Func<Task<OpResult>> Login(Acct a, string password) => () => SendAsync("login", () => Post("/api/auth/login", new { email = a.Email, password }));
    private Func<Task<OpResult>> Change(string access, string current, string next) => () => SendAsync("change", () => Post("/api/users/me/change-password", new { currentPassword = current, newPassword = next }, access));
    private Func<Task<OpResult>> Logout(string refresh, string access) => () => SendAsync("logout", () => Post("/api/auth/logout", new { RefreshToken = refresh, ClearCookie = false }, access));
    private Func<Task<OpResult>> Reset(Acct a, string token, string next) => () => SendAsync("reset", () => Post("/api/auth/reset-password", new { email = a.Email, token = Uri.EscapeDataString(token), newPassword = next, confirmPassword = next }));
    private Func<Task<OpResult>> AddEmail(string access, string email) => () => SendAsync("add-email", () => Post("/api/auth/email/add", new { email }, access));

    private async Task<Sess> SessionAsync(Acct a, string password = Password)
    {
        var login = await Login(a, password)();
        Assert.True(login.Status == HttpStatusCode.OK, $"sign-in for the scenario answered {(int)login.Status}: {login.Body}");
        return new Sess(login.AccessToken!, login.RefreshToken!);
    }

    private async Task<string> ResetTokenAsync(Acct a)
    {
        await using var scope = App.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await users.GeneratePasswordResetTokenAsync((await users.FindByIdAsync(a.UserId.ToString()))!);
    }

    private sealed record Row(string Hash, bool IsRevoked, DateTime ExpiresAt, Guid? FamilyId);

    private async Task<List<Row>> RowsFor(Guid userId)
    {
        await using var scope = App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.RefreshTokens.IgnoreQueryFilters().AsNoTracking().Where(t => t.UserId == userId)
            .Select(t => new Row(t.TokenHash, t.IsRevoked, t.ExpiresAt, t.FamilyId)).ToListAsync();
    }

    private static bool LiveRow(Row r) => !r.IsRevoked && r.ExpiresAt > DateTime.UtcNow;

    private async Task<int> LiveFor(Guid userId) => (await RowsFor(userId)).Count(LiveRow);

    /// <summary>
    /// The state audit every scenario ends with: no ORPHAN (a live token that no client was ever given) and no PHANTOM
    /// (a token a client was given that is not in the table: an apparent success whose transaction did not commit).
    /// </summary>
    private async Task AuditAsync(Acct a, IEnumerable<string?> handedToClients)
    {
        var handed = handedToClients.Where(t => t is not null).Select(t => HashOf(t!)).ToHashSet();
        var rows = await RowsFor(a.UserId);
        foreach (var row in rows.Where(LiveRow))
            Assert.True(handed.Contains(row.Hash), "ORPHAN: a live refresh token exists that was never handed to any client");
        foreach (var hash in handed)
            Assert.True(rows.Any(r => r.Hash == hash), "PHANTOM: a refresh token was handed to a client but is not in the table");
        Assert.All(rows, r => Assert.NotNull(r.FamilyId));
    }

    private sealed class Stats
    {
        public int Overlapped;
        public int Rounds;
        public readonly Dictionary<string, int> Outcomes = new();
        public readonly List<double> Millis = new();

        public void Add(OpResult[] results, bool overlapped)
        {
            Rounds++;
            if (overlapped) Overlapped++;
            var key = string.Join(" + ", results.Select(r => r.Succeeded || r.ErrorCode is null ? $"{r.Name}:{(int)r.Status}" : $"{r.Name}:{(int)r.Status}({r.ErrorCode})"));
            var finish = string.Join(">", results.OrderBy(r => r.EndTicks).Select(r => r.Name));
            key += $" [finished {finish}]";
            Outcomes[key] = Outcomes.GetValueOrDefault(key) + 1;
            ConcurrencyAudit.Write($"  round {Rounds}: overlapped={overlapped} {key}");
            foreach (var bad in results.Where(r => !r.Succeeded))
                ConcurrencyAudit.Write($"    {bad.Name} {(int)bad.Status} body={(bad.Body.Length > 200 ? bad.Body[..200] : bad.Body)}");
            Millis.AddRange(results.Select(r => r.Millis));
        }
    }

    private void Report(string scenario, Stats s)
    {
        var line = $"{scenario}: rounds={s.Rounds} overlapped={s.Overlapped}/{s.Rounds} outcomes=" +
                   string.Join(" | ", s.Outcomes.Select(o => $"{o.Key} x{o.Value}"));
        _output.WriteLine(line);
        ConcurrencyAudit.Write(line);
        Assert.True(s.Overlapped >= 1, $"{scenario}: no round actually overlapped, so nothing here was a concurrency test");
    }

    // ───────────────────────────── A1, A2, A3, A4, A5 ─────────────────────────────

    [Fact(DisplayName = "A1 refresh x change-password, started together, 6 rounds: the change always applies, the refresh either rotated before it or found a dead token, no session survives, no orphan, no phantom")]
    public async Task A1_RefreshAndChangePassword()
    {
        var stats = new Stats();
        for (var i = 0; i < Rounds; i++)
        {
            var a = await NewAcctAsync();
            var s = await SessionAsync(a);
            var (r, overlapped) = await ConcurrencyAudit.RaceAsync(Refresh(s.Refresh), Change(s.Access, Password, NewPw));
            stats.Add(r, overlapped);

            Assert.Equal(HttpStatusCode.NoContent, r[1].Status);
            Assert.True(r[0].Status is HttpStatusCode.OK or HttpStatusCode.Unauthorized, $"refresh answered {(int)r[0].Status}");
            Assert.Equal(0, await LiveFor(a.UserId));
            await AuditAsync(a, [s.Refresh, r[0].RefreshToken]);
        }

        Report("A1 refresh x change-password", stats);
    }

    [Fact(DisplayName = "A2 refresh x e-mail password reset, started together, 6 rounds")]
    public async Task A2_RefreshAndReset()
    {
        var stats = new Stats();
        for (var i = 0; i < Rounds; i++)
        {
            var a = await NewAcctAsync();
            var s = await SessionAsync(a);
            var token = await ResetTokenAsync(a);
            var (r, overlapped) = await ConcurrencyAudit.RaceAsync(Refresh(s.Refresh), Reset(a, token, ResetPw));
            stats.Add(r, overlapped);

            Assert.Equal(HttpStatusCode.OK, r[1].Status);
            Assert.True(r[0].Status is HttpStatusCode.OK or HttpStatusCode.Unauthorized, $"refresh answered {(int)r[0].Status}");
            Assert.Equal(0, await LiveFor(a.UserId));
            await AuditAsync(a, [s.Refresh, r[0].RefreshToken]);
        }

        Report("A2 refresh x reset-password", stats);
    }

    [Fact(DisplayName = "A3 refresh x add/change e-mail (rotates the security stamp, ends no session), 6 rounds: the refresh always succeeds, exactly one live session remains")]
    public async Task A3_RefreshAndAddEmail()
    {
        var stats = new Stats();
        for (var i = 0; i < Rounds; i++)
        {
            var a = await NewAcctAsync();
            var s = await SessionAsync(a);
            // AddEmail is only for an account without a CONFIRMED e-mail address.
            await ConcurrencyAudit.ExecAsync(ConnectionString, $"""UPDATE "Users" SET "EmailConfirmed" = false, "ConcurrencyStamp" = gen_random_uuid()::text WHERE "Id" = '{a.UserId}'""");
            var (r, overlapped) = await ConcurrencyAudit.RaceAsync(Refresh(s.Refresh), AddEmail(s.Access, $"new{Guid.NewGuid():N}@test.local"));
            stats.Add(r, overlapped);

            Assert.True(r[1].Succeeded, $"add e-mail answered {(int)r[1].Status}: {r[1].Body}");
            Assert.Equal(HttpStatusCode.OK, r[0].Status); // the stamp does not matter to a refresh token
            Assert.Equal(1, await LiveFor(a.UserId));
            await AuditAsync(a, [s.Refresh, r[0].RefreshToken]);
        }

        Report("A3 refresh x add-email", stats);
    }

    [Fact(DisplayName = "A4 refresh x sign-out of the SAME session, 6 rounds: no live token survives the sign-out whichever ran first")]
    public async Task A4_RefreshAndSignOutOfTheSameSession()
    {
        var stats = new Stats();
        for (var i = 0; i < Rounds; i++)
        {
            var a = await NewAcctAsync();
            var s = await SessionAsync(a);
            var (r, overlapped) = await ConcurrencyAudit.RaceAsync(Refresh(s.Refresh), Logout(s.Refresh, s.Access));
            stats.Add(r, overlapped);

            Assert.True(r[1].Status is HttpStatusCode.OK or HttpStatusCode.NoContent, $"sign-out answered {(int)r[1].Status}");
            Assert.True(r[0].Status is HttpStatusCode.OK or HttpStatusCode.Unauthorized, $"refresh answered {(int)r[0].Status}");
            Assert.Equal(0, await LiveFor(a.UserId)); // the sign-out ends the whole family, also the token the refresh just issued
            await AuditAsync(a, [s.Refresh, r[0].RefreshToken]);
        }

        Report("A4 refresh x sign-out (same session)", stats);
    }

    [Fact(DisplayName = "A5 refresh of the oldest session x sixth sign-in (session-limit eviction), 6 rounds: at most 5 live sessions, always exactly 5 afterwards, no orphan")]
    public async Task A5_RefreshAndEviction()
    {
        var stats = new Stats();
        for (var i = 0; i < Rounds; i++)
        {
            var a = await NewAcctAsync();
            var sessions = new List<Sess>();
            for (var k = 0; k < 5; k++) sessions.Add(await SessionAsync(a));
            var (r, overlapped) = await ConcurrencyAudit.RaceAsync(Refresh(sessions[0].Refresh), Login(a, Password));
            stats.Add(r, overlapped);

            Assert.Equal(HttpStatusCode.OK, r[1].Status);
            Assert.True(r[0].Status is HttpStatusCode.OK or HttpStatusCode.Unauthorized, $"refresh answered {(int)r[0].Status}");
            Assert.Equal(5, await LiveFor(a.UserId));
            await AuditAsync(a, sessions.Select(x => x.Refresh).Concat([r[0].RefreshToken, r[1].RefreshToken]));
        }

        Report("A5 refresh x eviction", stats);
    }

    // ───────────────────────────── A6, A10, A11 ─────────────────────────────

    [Fact(DisplayName = "A6 sign-in with the OLD password x change-password, 6 rounds: a session issued from the old credentials never survives")]
    public async Task A6_OldPasswordLoginAndChange()
    {
        var stats = new Stats();
        var refusedWhole = 0;
        for (var i = 0; i < Rounds; i++)
        {
            var a = await NewAcctAsync();
            var s = await SessionAsync(a);
            var (r, overlapped) = await ConcurrencyAudit.RaceAsync(Login(a, Password), Change(s.Access, Password, NewPw));
            stats.Add(r, overlapped);

            Assert.True(r[0].Status is HttpStatusCode.OK or HttpStatusCode.Unauthorized, $"login answered {(int)r[0].Status}");
            Assert.True(r[1].Status is HttpStatusCode.NoContent or HttpStatusCode.BadRequest, $"change answered {(int)r[1].Status}: {r[1].Body}");
            if (r[1].Status == HttpStatusCode.NoContent)
            {
                // applied: no session issued from the old credentials may survive
                Assert.Equal(0, await LiveFor(a.UserId));
            }
            else
            {
                // refused whole: the old password must still be the password, nothing half-applied
                var verify = await Login(a, Password)();
                Assert.Equal(HttpStatusCode.OK, verify.Status);
                Assert.NotEqual(HttpStatusCode.OK, (await Login(a, NewPw)()).Status);
                refusedWhole++;
                await AuditAsync(a, [s.Refresh, r[0].RefreshToken, verify.RefreshToken]);
                continue;
            }

            await AuditAsync(a, [s.Refresh, r[0].RefreshToken]);
        }

        ConcurrencyAudit.Write($"A6 change refused whole (400) in {refusedWhole}/{Rounds} rounds");
        Report("A6 old-password login x change-password", stats);
    }

    [Fact(DisplayName = "A10 change-password x change-password (same current password, different new ones), 6 rounds: exactly one applies, only its password works, no session survives")]
    public async Task A10_ChangeAndChange()
    {
        var stats = new Stats();
        for (var i = 0; i < Rounds; i++)
        {
            var a = await NewAcctAsync();
            var s1 = await SessionAsync(a);
            var s2 = await SessionAsync(a);
            var (r, overlapped) = await ConcurrencyAudit.RaceAsync(Change(s1.Access, Password, NewPw), Change(s2.Access, Password, OtherPw));
            stats.Add(r, overlapped);

            Assert.Equal(1, r.Count(x => x.Status == HttpStatusCode.NoContent));
            Assert.Equal(1, r.Count(x => x.Status == HttpStatusCode.BadRequest));
            Assert.Equal(0, await LiveFor(a.UserId));
            var winner = r[0].Status == HttpStatusCode.NoContent ? NewPw : OtherPw;
            var loser = winner == NewPw ? OtherPw : NewPw;
            var win = await Login(a, winner)();
            Assert.Equal(HttpStatusCode.OK, win.Status);
            Assert.NotEqual(HttpStatusCode.OK, (await Login(a, loser)()).Status);
            Assert.NotEqual(HttpStatusCode.OK, (await Login(a, Password)()).Status);
            await AuditAsync(a, [s1.Refresh, s2.Refresh, win.RefreshToken]);
        }

        Report("A10 change-password x change-password", stats);
    }

    [Fact(DisplayName = "A11 password reset x password reset (two valid tokens), 6 rounds: exactly one applies (the other token died with the stamp), only its password works, no session survives")]
    public async Task A11_ResetAndReset()
    {
        var stats = new Stats();
        for (var i = 0; i < Rounds; i++)
        {
            var a = await NewAcctAsync();
            var s = await SessionAsync(a);
            var t1 = await ResetTokenAsync(a);
            var t2 = await ResetTokenAsync(a);
            var (r, overlapped) = await ConcurrencyAudit.RaceAsync(Reset(a, t1, ResetPw), Reset(a, t2, OtherPw));
            stats.Add(r, overlapped);

            Assert.Equal(1, r.Count(x => x.Status == HttpStatusCode.OK));
            Assert.Equal(1, r.Count(x => x.Status == HttpStatusCode.BadRequest));
            Assert.Equal(0, await LiveFor(a.UserId));
            var winner = r[0].Status == HttpStatusCode.OK ? ResetPw : OtherPw;
            var win = await Login(a, winner)();
            Assert.Equal(HttpStatusCode.OK, win.Status);
            Assert.NotEqual(HttpStatusCode.OK, (await Login(a, winner == ResetPw ? OtherPw : ResetPw)()).Status);
            await AuditAsync(a, [s.Refresh, win.RefreshToken]);
        }

        Report("A11 reset x reset", stats);
    }

    // ───────────────────────────── A12, A13, A14, A15 ─────────────────────────────

    [Fact(DisplayName = "A12 sign-out of one session x refresh of ANOTHER session of the same user, 6 rounds: the other session is untouched (no collateral damage)")]
    public async Task A12_SignOutAndRefreshOfAnotherSession()
    {
        var stats = new Stats();
        for (var i = 0; i < Rounds; i++)
        {
            var a = await NewAcctAsync();
            var out1 = await SessionAsync(a);
            var other = await SessionAsync(a);
            var (r, overlapped) = await ConcurrencyAudit.RaceAsync(Logout(out1.Refresh, out1.Access), Refresh(other.Refresh));
            stats.Add(r, overlapped);

            Assert.True(r[0].Status is HttpStatusCode.OK or HttpStatusCode.NoContent, $"sign-out answered {(int)r[0].Status}");
            Assert.Equal(HttpStatusCode.OK, r[1].Status);
            Assert.Equal(1, await LiveFor(a.UserId)); // only the refreshed session lives on
            await AuditAsync(a, [out1.Refresh, other.Refresh, r[1].RefreshToken]);
        }

        Report("A12 sign-out x refresh (other session)", stats);
    }

    [Fact(DisplayName = "A13 eight concurrent refreshes with the SAME token, 6 rounds: one family only, every live token was handed to a caller, one sign-out ends all of them")]
    public async Task A13_SameTokenRefreshStorm()
    {
        var stats = new Stats();
        for (var i = 0; i < Rounds; i++)
        {
            var a = await NewAcctAsync();
            var s = await SessionAsync(a);
            var (r, overlapped) = await ConcurrencyAudit.RaceAsync(Enumerable.Range(0, 8).Select(_ => Refresh(s.Refresh)).ToArray());
            stats.Add(r, overlapped);

            Assert.Contains(r, x => x.Status == HttpStatusCode.OK);
            Assert.All(r, x => Assert.True(x.Status is HttpStatusCode.OK or HttpStatusCode.Unauthorized, $"answered {(int)x.Status}"));
            var rows = await RowsFor(a.UserId);
            // By design (R-02 grace window) every caller that won or replayed within the grace gets its OWN new token.
            // What must hold: ONE family, no orphan/phantom. What is RECORDED (finding F-14): how many of the tokens
            // answered with 200 were already ended (session-cap trim of the siblings) when the caller received them.
            Assert.Single(rows.Select(x => x.FamilyId).Distinct());
            var live = rows.Where(LiveRow).ToList();
            var ok = r.Count(x => x.Status == HttpStatusCode.OK);
            var deadOnArrival = r.Count(x => x.Status == HttpStatusCode.OK && !live.Any(l => l.Hash == HashOf(x.RefreshToken!)));
            ConcurrencyAudit.Write($"  A13 round {i + 1}: 200 answers={ok} live tokens={live.Count} handed-but-already-ended={deadOnArrival}");
            // F-14 (controlled remediation 2026-12-20): the cap is on SESSIONS. The 8 siblings are ONE session, so all of them
            // are live, none was ended on arrival, and the number of distinct live sessions is within the cap.
            Assert.True(live.Select(x => x.FamilyId).Distinct().Count() <= 5, $"{live.Select(x => x.FamilyId).Distinct().Count()} live sessions exceeds the cap");
            Assert.Equal(0, deadOnArrival);
            Assert.Equal(ok, live.Count);
            await AuditAsync(a, new[] { s.Refresh }.Concat(r.Select(x => x.RefreshToken)));

            // one sign-out with any of the new tokens must end the WHOLE family (no surviving sibling)
            var any = r.First(x => x.Status == HttpStatusCode.OK);
            var logout = await Logout(any.RefreshToken!, any.AccessToken!)();
            Assert.Equal(HttpStatusCode.NoContent, logout.Status);
            Assert.Equal(0, await LiveFor(a.UserId));
        }

        Report("A13 same-token refresh storm", stats);
    }

    [Fact(DisplayName = "A14 five sessions of one user refresh together, 6 rounds: all succeed, five distinct live tokens, five families")]
    public async Task A14_DifferentSessionsOfOneUser()
    {
        var stats = new Stats();
        for (var i = 0; i < Rounds; i++)
        {
            var a = await NewAcctAsync();
            var sessions = new List<Sess>();
            for (var k = 0; k < 5; k++) sessions.Add(await SessionAsync(a));
            var (r, overlapped) = await ConcurrencyAudit.RaceAsync(sessions.Select(x => Refresh(x.Refresh)).ToArray());
            stats.Add(r, overlapped);

            Assert.All(r, x => Assert.Equal(HttpStatusCode.OK, x.Status));
            var live = (await RowsFor(a.UserId)).Where(LiveRow).ToList();
            Assert.Equal(5, live.Count);
            Assert.Equal(5, live.Select(x => x.FamilyId).Distinct().Count());
            await AuditAsync(a, sessions.Select(x => x.Refresh).Concat(r.Select(x => x.RefreshToken)));
        }

        Report("A14 five sessions of one user", stats);
    }

    [Fact(DisplayName = "A15 user A's session lock is held: the refreshes of eight OTHER users all complete while A's own refresh is still blocked (no global lock)")]
    public async Task A15_OtherUsersAreNotBlockedByOneUsersLock()
    {
        var a = await NewAcctAsync();
        var sa = await SessionAsync(a);
        var others = new List<(Acct Acct, Sess Session)>();
        for (var k = 0; k < 8; k++)
        {
            var o = await NewAcctAsync();
            others.Add((o, await SessionAsync(o)));
        }

        await using var holder = await SessionLockHolder.AcquireAsync(ConnectionString, a.UserId);
        var blocked = Refresh(sa.Refresh)();
        await holder.WaitForWaiterAsync(ConnectionString, atLeast: 1);

        var (r, overlapped) = await ConcurrencyAudit.RaceAsync(others.Select(o => Refresh(o.Session.Refresh)).ToArray());
        // The decisive fact, no timing assumption: the eight finished while A's request is STILL waiting for the lock.
        Assert.False(blocked.IsCompleted, "A's refresh finished although its lock was held: the lock is not what it was supposed to be");
        Assert.All(r, x => Assert.Equal(HttpStatusCode.OK, x.Status));
        var line = $"A15 other users while one user's lock is held: overlapped={overlapped} max={r.Max(x => x.Millis):F0}ms median={r.OrderBy(x => x.Millis).ElementAt(4).Millis:F0}ms";
        _output.WriteLine(line);
        ConcurrencyAudit.Write(line);

        await holder.CommitAsync();
        Assert.Equal(HttpStatusCode.OK, (await blocked).Status);
    }

    // ───────────────────────────── F-14: duplicate refresh at the session cap ─────────────────────────────

    private async Task<(Acct Acct, List<Sess> Sessions)> UserAtCapAsync()
    {
        var a = await NewAcctAsync();
        var sessions = new List<Sess>();
        for (var k = 0; k < 5; k++) sessions.Add(await SessionAsync(a));
        Assert.Equal(5, await LiveFor(a.UserId));
        return (a, sessions);
    }

    private async Task<bool> FamilyLiveAsync(Guid userId, string refreshToken)
    {
        var rows = await RowsFor(userId);
        var family = rows.Single(r => r.Hash == HashOf(refreshToken)).FamilyId;
        return rows.Any(r => r.FamilyId == family && LiveRow(r));
    }

    [Fact(DisplayName = "F-14a user at the session cap: one DUPLICATE refresh (same token twice, one after the other, inside the grace window) must not sign another device out")]
    public async Task F14a_DuplicateRefreshAtCap_DoesNotEvictAnotherDevice()
    {
        var (a, sessions) = await UserAtCapAsync();
        var newest = sessions[4];
        var oldestOther = sessions[0];

        Assert.Equal(HttpStatusCode.OK, (await Refresh(newest.Refresh)()).Status);   // the rotation
        var replay = await Refresh(newest.Refresh)();                                  // the duplicate (second tab, retry)
        Assert.Equal(HttpStatusCode.OK, replay.Status);

        var oldestStillLive = await FamilyLiveAsync(a.UserId, oldestOther.Refresh);
        ConcurrencyAudit.Write($"F-14a: other device (oldest session) still signed in after ONE duplicate refresh = {oldestStillLive}; live families = {(await RowsFor(a.UserId)).Where(LiveRow).Select(x => x.FamilyId).Distinct().Count()}");
        Assert.True(oldestStillLive, "F-14: a duplicate refresh of the newest session ended ANOTHER device's session (Superseded)");
    }

    [Fact(DisplayName = "F-14b user at the session cap: two tabs refresh the same token at the same instant, 6 rounds: no other device is signed out")]
    public async Task F14b_ConcurrentDuplicateRefreshAtCap_DoesNotEvictAnotherDevice()
    {
        var evicted = 0;
        for (var i = 0; i < Rounds; i++)
        {
            var (a, sessions) = await UserAtCapAsync();
            var (r, _) = await ConcurrencyAudit.RaceAsync(Refresh(sessions[4].Refresh), Refresh(sessions[4].Refresh));
            Assert.All(r, x => Assert.Equal(HttpStatusCode.OK, x.Status));
            var lost = 0;
            for (var k = 0; k < 4; k++)
                if (!await FamilyLiveAsync(a.UserId, sessions[k].Refresh)) lost++;
            ConcurrencyAudit.Write($"  F-14b round {i + 1}: other devices signed out by the duplicate = {lost}");
            if (lost > 0) evicted++;
        }

        ConcurrencyAudit.Write($"F-14b: rounds where another device was signed out: {evicted}/{Rounds}");
        Assert.Equal(0, evicted);
    }
}
