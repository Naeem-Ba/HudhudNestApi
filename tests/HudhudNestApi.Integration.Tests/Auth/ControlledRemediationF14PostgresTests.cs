using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using HudhudNestApi.Infrastructure.Identity.Services;
using HudhudNestApi.Infrastructure.Auth.Repositories;
using HudhudNestApi.Infrastructure.Persistence;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// Controlled remediation 2026-12-20, finding F-14: the session cap counted refresh TOKENS, so a duplicate refresh inside
/// the grace window (a sibling token of the same sign-in) used up a place of the cap and pushed ANOTHER device's whole
/// session out. The cap counts sessions now (one sign-in and everything rotated or replayed from it). These tests pin the
/// logical-session model at the repository (cap 3, real PostgreSQL, rows written directly where the scenario needs a legacy
/// token) and over HTTP (cap 5, the product default). Synthetic accounts only.
/// </summary>
[Collection("AuthPostgres")]
public sealed class ControlledRemediationF14PostgresTests : SessionFamilyPostgresTestBase
{
    protected override void ConfigureHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder) => TestIpHost.Configure(builder);

    // ───────────────────────────── repository level (cap 3) ─────────────────────────────

    private const string Ip = "198.51.100.7";

    private (AppDbContext Db, RefreshTokenRepository Repo, IServiceScope Scope) NewRepository(int cap = 3)
    {
        var scope = App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var repo = new RefreshTokenRepository(
            db,
            Options.Create(new JwtOptions { MaxActiveSessions = cap, RefreshReuseGraceSeconds = 60 }),
            NullLogger<RefreshTokenRepository>.Instance);
        return (db, repo, scope);
    }

    private static async Task ExecAsync(string sql) => await ConcurrencyAudit.ExecAsync(ConnectionString, sql);

    private async Task<List<(string Raw, Guid? Family, bool Live)>> StateAsync(AppDbContext db, Guid userId, params string[] raws)
    {
        var rows = await db.RefreshTokens.AsNoTracking().IgnoreQueryFilters().Where(t => t.UserId == userId).ToListAsync();
        var now = DateTime.UtcNow;
        return raws.Select(raw =>
        {
            var row = rows.Single(r => r.TokenHash == HashOf(raw).ToUpperInvariant() || r.TokenHash == HashOf(raw));
            return (raw, row.FamilyId, !row.IsRevoked && row.ExpiresAt > now);
        }).ToList();
    }

    private static async Task<int> LiveSessionsAsync(AppDbContext db, Guid userId)
    {
        var now = DateTime.UtcNow;
        var live = await db.RefreshTokens.AsNoTracking().IgnoreQueryFilters()
            .Where(t => t.UserId == userId && !t.IsRevoked && t.ExpiresAt > now)
            .Select(t => new { t.Id, t.FamilyId }).ToListAsync();
        return live.Select(t => t.FamilyId ?? t.Id).Distinct().Count();
    }

    private async Task<Guid> NewUserAsync() => (await Database.SeedUserAsync($"f14{Guid.NewGuid():N}@test.local")).IdentityId;

    [Fact(DisplayName = "F-14 cap boundary: with cap 3 the third sign-in leaves three sessions, the fourth ends exactly the oldest one (all of its tokens), the newer two and the new one stay")]
    public async Task CapBoundary_EndsExactlyTheOldestSession()
    {
        var (db, repo, scope) = NewRepository();
        using var _ = scope;
        var user = await NewUserAsync();

        foreach (var name in new[] { "s1", "s2", "s3" }) { await repo.AddAsync(user, name, Ip); await Task.Delay(15); }
        Assert.Equal(3, await LiveSessionsAsync(db, user));

        await repo.AddAsync(user, "s4", Ip);
        var state = await StateAsync(db, user, "s1", "s2", "s3", "s4");
        Assert.Equal(new[] { false, true, true, true }, state.Select(s => s.Live).ToArray());
        Assert.Equal(3, await LiveSessionsAsync(db, user));
    }

    [Fact(DisplayName = "F-14 rotation and replays are one session: rotating the newest session and replaying its old token five times ends nobody else, however many sibling tokens exist")]
    public async Task RotationAndReplays_AddNoSession_AndEndNoOtherSession()
    {
        var (db, repo, scope) = NewRepository();
        using var _ = scope;
        var user = await NewUserAsync();
        foreach (var name in new[] { "d1", "d2", "d3" }) { await repo.AddAsync(user, name, Ip); await Task.Delay(15); }

        var d3 = (await repo.GetByRefreshTokenAsync("d3"))!;
        await repo.RevokeIfActiveAsync(d3.Id, DateTime.UtcNow, Ip, "d3-next");
        await repo.AddRotatedAsync(d3, "d3-next", Ip);
        var rotated = (await repo.GetByRefreshTokenAsync("d3"))!;
        for (var i = 0; i < 5; i++) await repo.AddRotatedAsync(rotated, $"d3-replay-{i}", Ip);

        var state = await StateAsync(db, user, "d1", "d2", "d3-next", "d3-replay-0", "d3-replay-4");
        Assert.All(state, s => Assert.True(s.Live, $"{s.Raw} must be live"));
        Assert.Single(state.Skip(2).Select(s => s.Family).Distinct()); // the rotated token and the replays: one family
        Assert.Equal(3, await LiveSessionsAsync(db, user));
    }

    [Fact(DisplayName = "F-14 the rotated session is protected even when it is the OLDEST of an over-full account: the oldest OTHER session is the one that goes")]
    public async Task ProtectedFamily_IsNeverSelected()
    {
        var (db, repo, scope) = NewRepository();
        using var _ = scope;
        var user = await NewUserAsync();
        foreach (var name in new[] { "p1", "p2", "p3", "p4" }) { await repo.AddAsync(user, name, Ip); await Task.Delay(15); }
        // an over-full account: cap 3, but 4 sessions were live (a lowered limit): p1 is the oldest and the one being rotated
        var live = await db.RefreshTokens.IgnoreQueryFilters().CountAsync(t => t.UserId == user && !t.IsRevoked);
        if (live < 4) await ExecAsync($"""UPDATE "RefreshTokens" SET "IsRevoked" = false, "RevokedAt" = NULL, "ReplacedByTokenHash" = NULL WHERE "UserId" = '{user}'""");
        db.ChangeTracker.Clear();
        Assert.Equal(4, await LiveSessionsAsync(db, user));

        var p1 = (await repo.GetByRefreshTokenAsync("p1"))!;
        await repo.RevokeIfActiveAsync(p1.Id, DateTime.UtcNow, Ip, "p1-next");
        await repo.AddRotatedAsync(p1, "p1-next", Ip);

        var state = await StateAsync(db, user, "p1-next", "p2", "p3", "p4");
        Assert.True(state[0].Live, "the session being rotated must keep its new token");
        Assert.False(state[1].Live, "the oldest OTHER session must be the one ended");
        Assert.True(state[2].Live && state[3].Live);
        Assert.Equal(3, await LiveSessionsAsync(db, user));
    }

    [Fact(DisplayName = "F-14 legacy tokens without FamilyId: each is its own session; a new sign-in ends exactly the oldest legacy one; rotating a legacy token gives it a family and ends nobody")]
    public async Task LegacyTokensWithoutFamily_AreCountedOncePerToken()
    {
        var (db, repo, scope) = NewRepository();
        using var _ = scope;
        var user = await NewUserAsync();
        foreach (var name in new[] { "L1", "L2", "L3" }) { await repo.AddAsync(user, name, Ip); await Task.Delay(15); }
        await ExecAsync($"""UPDATE "RefreshTokens" SET "FamilyId" = NULL WHERE "UserId" = '{user}'""");
        db.ChangeTracker.Clear();

        // rotating the newest legacy token: it gets a family, nobody is ended (3 sessions = the cap)
        var l3 = (await repo.GetByRefreshTokenAsync("L3"))!;
        Assert.Null(l3.FamilyId);
        await repo.RevokeIfActiveAsync(l3.Id, DateTime.UtcNow, Ip, "L3-next");
        await repo.AddRotatedAsync(l3, "L3-next", Ip);
        var afterRotation = await StateAsync(db, user, "L1", "L2", "L3-next");
        Assert.All(afterRotation, s => Assert.True(s.Live));
        Assert.NotNull(afterRotation[2].Family);

        // a sign-in: one of the three goes, the oldest legacy one
        await repo.AddAsync(user, "L4", Ip);
        var afterSignIn = await StateAsync(db, user, "L1", "L2", "L3-next", "L4");
        Assert.Equal(new[] { false, true, true, true }, afterSignIn.Select(s => s.Live).ToArray());
    }

    [Fact(DisplayName = "F-14 ending a session ends ALL of its sibling tokens and none of another session's; another account is never touched")]
    public async Task EvictionIsScopedToTheSessionAndTheAccount()
    {
        var (db, repo, scope) = NewRepository();
        using var _ = scope;
        var user = await NewUserAsync();
        var other = await NewUserAsync();
        foreach (var name in new[] { "o1", "o2" }) { await repo.AddAsync(other, name, Ip); }
        await repo.AddAsync(user, "e1", Ip); await Task.Delay(15);
        // e1 gets two sibling tokens (replays inside the grace window)
        var e1 = (await repo.GetByRefreshTokenAsync("e1"))!;
        await repo.RevokeIfActiveAsync(e1.Id, DateTime.UtcNow, Ip, "e1-next");
        await repo.AddRotatedAsync(e1, "e1-next", Ip);
        var e1Rotated = (await repo.GetByRefreshTokenAsync("e1"))!;
        await repo.AddRotatedAsync(e1Rotated, "e1-sibling", Ip); await Task.Delay(15);
        await repo.AddAsync(user, "e2", Ip); await Task.Delay(15);
        await repo.AddAsync(user, "e3", Ip); await Task.Delay(15);

        // the fourth sign-in: e1 (with BOTH of its live tokens) is the oldest session and goes; e2, e3 stay
        await repo.AddAsync(user, "e4", Ip);
        var state = await StateAsync(db, user, "e1-next", "e1-sibling", "e2", "e3", "e4");
        Assert.Equal(new[] { false, false, true, true, true }, state.Select(s => s.Live).ToArray());
        Assert.All(await StateAsync(db, other, "o1", "o2"), s => Assert.True(s.Live));
    }

    [Fact(DisplayName = "F-14 the session being rotated keeps ALL of its sibling tokens when another session has to go (over-full account): nothing of the protected session is revoked")]
    public async Task ProtectedFamily_KeepsItsSiblings_WhenAnotherSessionIsEnded()
    {
        var (db, repo, scope) = NewRepository();
        using var _ = scope;
        var user = await NewUserAsync();
        foreach (var name in new[] { "q1", "q2", "q3", "q4" }) { await repo.AddAsync(user, name, Ip); await Task.Delay(15); }
        // q1 was ended by q4's sign-in (cap 3). q4 is rotated and replayed once: two live tokens of ONE session.
        var q4 = (await repo.GetByRefreshTokenAsync("q4"))!;
        await repo.RevokeIfActiveAsync(q4.Id, DateTime.UtcNow, Ip, "q4-next");
        await repo.AddRotatedAsync(q4, "q4-next", Ip);
        var rotated = (await repo.GetByRefreshTokenAsync("q4"))!;
        await repo.AddRotatedAsync(rotated, "q4-sibling", Ip);
        Assert.All(await StateAsync(db, user, "q2", "q3", "q4-next", "q4-sibling"), s => Assert.True(s.Live));

        // the account becomes over-full (a lowered limit is modelled by bringing q1 back to life): 4 sessions, cap 3
        await ExecAsync($"""UPDATE "RefreshTokens" SET "IsRevoked" = false, "RevokedAt" = NULL, "ReplacedByTokenHash" = NULL WHERE "UserId" = '{user}' AND "TokenHash" = '{HashOf("q1")}'""");
        db.ChangeTracker.Clear();
        Assert.Equal(4, await LiveSessionsAsync(db, user));

        // one more replay of the rotated token: the trim has to end the oldest OTHER session (q1) while the protected
        // session already holds two live tokens; neither of them (nor the new one) may be touched.
        await repo.AddRotatedAsync(rotated, "q4-sibling-2", Ip);

        var state = await StateAsync(db, user, "q1", "q2", "q3", "q4-next", "q4-sibling", "q4-sibling-2");
        Assert.Equal(new[] { false, true, true, true, true, true }, state.Select(s => s.Live).ToArray());
    }

    [Fact(DisplayName = "F-14 other accounts do not take places of the cap: three NEWER sessions of another account do not push this account's sessions out")]
    public async Task OtherAccountsNewerSessions_DoNotCountAgainstTheCap()
    {
        var (db, repo, scope) = NewRepository();
        using var _ = scope;
        var user = await NewUserAsync();
        var other = await NewUserAsync();
        foreach (var name in new[] { "m1", "m2" }) { await repo.AddAsync(user, name, Ip); await Task.Delay(15); }
        foreach (var name in new[] { "x1", "x2", "x3" }) { await repo.AddAsync(other, name, Ip); await Task.Delay(15); }

        await repo.AddAsync(user, "m3", Ip); // three sessions of this account = the cap: nobody of this account may go
        Assert.All(await StateAsync(db, user, "m1", "m2", "m3"), s => Assert.True(s.Live));
        Assert.All(await StateAsync(db, other, "x1", "x2", "x3"), s => Assert.True(s.Live));
    }

    [Fact(DisplayName = "F-14 a session's recency is its NEWEST live token: after a replay the replayed session outranks a session that was refreshed between the rotation and the replay")]
    public async Task SessionRecency_IsItsNewestLiveToken()
    {
        var (db, repo, scope) = NewRepository();
        using var _ = scope;
        var user = await NewUserAsync();
        foreach (var name in new[] { "A", "B", "C" }) { await repo.AddAsync(user, name, Ip); await Task.Delay(15); }

        async Task RotateAsync(string raw, string next)
        {
            var record = (await repo.GetByRefreshTokenAsync(raw))!;
            await repo.RevokeIfActiveAsync(record.Id, DateTime.UtcNow, Ip, next);
            await repo.AddRotatedAsync(record, next, Ip);
            await Task.Delay(15);
        }

        await RotateAsync("A", "A1");
        await RotateAsync("B", "B1");
        await RotateAsync("C", "C1");
        // a replay of A's old token (inside the grace window): A now has two live tokens, the newer one is the newest of all
        var oldA = (await repo.GetByRefreshTokenAsync("A"))!;
        await repo.AddRotatedAsync(oldA, "A2", Ip);
        await Task.Delay(15);

        // recency: A (A2 newest) > C (C1) > B (B1). Cap 3: a new sign-in keeps two others: A and C; B goes.
        await repo.AddAsync(user, "D", Ip);
        var state = await StateAsync(db, user, "A1", "A2", "B1", "C1", "D");
        Assert.Equal(new[] { true, true, false, true, true }, state.Select(s => s.Live).ToArray());
    }

    // ───────────────────────────── over HTTP (cap 5) ─────────────────────────────

    private async Task<(HttpStatusCode Status, string? Refresh)> SendAsync(string path, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("X-Test-Ip", TestIpHost.NextIp());
        using var response = await Client.SendAsync(request);
        string? refresh = null;
        if (response.IsSuccessStatusCode && response.Headers.TryGetValues("Set-Cookie", out var cookies))
            refresh = cookies.Where(c => c.StartsWith("refresh_token=", StringComparison.Ordinal)).Select(c => Uri.UnescapeDataString(c.Split(';')[0]["refresh_token=".Length..])).FirstOrDefault();
        return (response.StatusCode, refresh);
    }

    private async Task<string> SessionAsync()
    {
        var (status, refresh) = await SendAsync("/api/auth/login", new { email = Email, password = Password });
        Assert.Equal(HttpStatusCode.OK, status);
        return refresh!;
    }

    private static async Task<bool> SessionLiveAsync(string refresh)
    {
        var family = await ConcurrencyAudit.ScalarAsync(ConnectionString,
            $"""SELECT count(*) FROM "RefreshTokens" r WHERE NOT r."IsRevoked" AND r."ExpiresAt" > (now() at time zone 'utc') AND r."FamilyId" = (SELECT "FamilyId" FROM "RefreshTokens" WHERE "TokenHash" = '{HashOf(refresh)}')""");
        return family > 0;
    }

    [Fact(DisplayName = "F-14 mixed concurrent refreshes at the cap: two tabs of one device with the SAME token and four other devices with their own tokens, all at once, 4 rounds: every answer 200, five live sessions, nobody signed out")]
    public async Task ConcurrentMixedRefreshes_AtTheCap_KeepEverySession()
    {
        for (var round = 0; round < 4; round++)
        {
            await ExecAsync($"""DELETE FROM "RefreshTokens" WHERE "UserId" = '{UserId}'""");
            var sessions = new List<string>();
            for (var i = 0; i < 5; i++) { sessions.Add(await SessionAsync()); await Task.Delay(10); }

            var calls = new[] { sessions[4], sessions[4], sessions[3], sessions[2], sessions[1], sessions[0] }
                .Select(token => (Func<Task<(HttpStatusCode Status, string? Refresh)>>)(() => SendAsync("/api/auth/refresh", new { RefreshToken = token }))).ToArray();
            var results = await Task.WhenAll(calls.Select(call => Task.Run(call)));

            Assert.All(results, r => Assert.Equal(HttpStatusCode.OK, r.Status));
            foreach (var token in sessions) Assert.True(await SessionLiveAsync(token), $"round {round}: a session was ended by the refreshes");
            var liveSessions = await ConcurrencyAudit.ScalarAsync(ConnectionString,
                $"""SELECT count(DISTINCT "FamilyId") FROM "RefreshTokens" WHERE "UserId" = '{UserId}' AND NOT "IsRevoked" AND "ExpiresAt" > (now() at time zone 'utc')""");
            Assert.Equal(5, liveSessions);
        }
    }

    [Fact(DisplayName = "F-14 over HTTP: the sixth sign-in of an account at the cap ends exactly one session (the one whose newest token is the oldest) and a refresh of a session moves it to the front")]
    public async Task SixthSignIn_EndsTheLeastRecentlyActiveSession()
    {
        var sessions = new List<string>();
        for (var i = 0; i < 5; i++) { sessions.Add(await SessionAsync()); await Task.Delay(20); }

        // session 0 is the oldest sign-in, but it is refreshed now: it is the most recently active
        var (status, rotated0) = await SendAsync("/api/auth/refresh", new { RefreshToken = sessions[0] });
        Assert.Equal(HttpStatusCode.OK, status);
        await Task.Delay(20);

        await SessionAsync(); // the sixth sign-in
        Assert.True(await SessionLiveAsync(rotated0!), "the refreshed session must survive");
        Assert.False(await SessionLiveAsync(sessions[1]), "the least recently active session must go");
        foreach (var token in sessions.Skip(2)) Assert.True(await SessionLiveAsync(token));
    }
}
