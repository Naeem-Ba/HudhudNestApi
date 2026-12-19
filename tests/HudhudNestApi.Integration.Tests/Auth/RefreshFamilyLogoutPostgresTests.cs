using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Infrastructure.Persistence;
using Xunit;
using Xunit.Abstractions;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// Refresh-token rotation against sign-out on a real PostgreSQL (R-02 and the server side of R-04 of the logout audit).
///
/// Two kinds of test live here, and the names say which:
/// - plain tests state behaviour that is correct today and must stay correct;
/// - "KNOWN DEFECT" tests pin what the server does TODAY where that is wrong. They pass on the current code on purpose, so
///   the defect is reproducible and cannot be forgotten; the day the server is fixed (a decision that needs a design, see
///   the audit report) they fail and must be turned into the correct expectation (the comment above each one says what).
///   They are not skipped, not weakened and not hidden.
///
/// Everything is synthetic: a seeded throw-away account, no real token, no network.
/// </summary>
[Collection("AuthPostgres")]
[Trait("Category", "Integration")]
[Trait("Feature", "Auth")]
public sealed class RefreshFamilyLogoutPostgresTests : IAsyncLifetime
{
    private const string Password = "StrongPass!123"; // SeedUserAsync's fixed throw-away password

    private readonly ITestOutputHelper _output;
    private readonly PostgresAuthTestFactory _database = new();
    private readonly string _marker = $"rf{Guid.NewGuid():N}";
    private WebApplicationFactory<Program> _app = null!;
    private HttpClient _client = null!;
    private string _email = null!;

    public RefreshFamilyLogoutPostgresTests(ITestOutputHelper output) => _output = output;

    public async Task InitializeAsync()
    {
        await _database.PrepareDatabaseAsync();
        _app = _database.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, config) =>
        {
            // Short window so "after the grace window" is testable; everything else is the product default.
            var settings = new Dictionary<string, string?> { ["Jwt:RefreshReuseGraceSeconds"] = "2" };
            config.AddInMemoryCollection(settings);
        }));
        _client = _app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        _email = $"{_marker}@test.local";
        await _database.SeedUserAsync(_email);
    }

    public Task DisposeAsync()
    {
        _client.Dispose();
        _app.Dispose();
        _database.Dispose();
        return Task.CompletedTask;
    }

    private sealed record Session(string Access, string Refresh);

    private static string RefreshCookie(HttpResponseMessage response) =>
        Uri.UnescapeDataString(response.Headers.GetValues("Set-Cookie")
            .First(c => c.StartsWith("refresh_token=", StringComparison.Ordinal))
            .Split(';')[0]["refresh_token=".Length..]);

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private async Task<Session> LoginAsync()
    {
        var login = await _client.PostAsJsonAsync("/api/auth/login", new { email = _email, password = Password });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return new Session((await Json(login)).GetProperty("accessToken").GetString()!, RefreshCookie(login));
    }

    private async Task<(HttpStatusCode Status, Session? Session, string? Code)> RefreshAsync(string refresh)
    {
        var response = await _client.PostAsJsonAsync("/api/auth/refresh", new { RefreshToken = refresh });
        if (response.StatusCode != HttpStatusCode.OK)
        {
            var body = await Json(response);
            return (response.StatusCode, null, body.TryGetProperty("errorCode", out var c) ? c.GetString() : null);
        }

        return (response.StatusCode, new Session((await Json(response)).GetProperty("accessToken").GetString()!, RefreshCookie(response)), null);
    }

    private async Task<HttpResponseMessage> LogoutAsync(string refresh, string? bearer)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout")
        {
            Content = JsonContent.Create(new { RefreshToken = refresh })
        };
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await _client.SendAsync(request);
    }

    /// <summary>Does the server still hold this token as a live session? Reads the table, so it consumes nothing.</summary>
    private async Task<bool> IsLiveAsync(string refresh)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(refresh)));
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTime.UtcNow;
        return await db.RefreshTokens.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(t => t.TokenHash == hash && !t.IsRevoked && t.ExpiresAt > now);
    }

    private async Task<int> LiveCountAsync()
    {
        await using var scope = _app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = DateTime.UtcNow;
        return await db.RefreshTokens.IgnoreQueryFilters().AsNoTracking().CountAsync(t => !t.IsRevoked && t.ExpiresAt > now);
    }

    // ───────────────────────────── correct today, must stay correct ─────────────────────────────

    [Fact(DisplayName = "Sign-out with the current token ends that session; the token is then dead (revoked, not theft) and another device is untouched")]
    public async Task Logout_WithTheCurrentToken_EndsOnlyThatSession()
    {
        var phone = await LoginAsync();
        var tablet = await LoginAsync();

        Assert.Equal(HttpStatusCode.NoContent, (await LogoutAsync(phone.Refresh, phone.Access)).StatusCode);

        Assert.False(await IsLiveAsync(phone.Refresh));
        var replay = await RefreshAsync(phone.Refresh);
        Assert.Equal(HttpStatusCode.Unauthorized, replay.Status);
        Assert.Equal("REFRESH_TOKEN_REVOKED", replay.Code); // a signed-out token is dead but is not read as theft
        Assert.True(await IsLiveAsync(tablet.Refresh), "the other device's session must survive");
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(tablet.Refresh)).Status);
    }

    [Fact(DisplayName = "A signed-out token presented again is always 'revoked', inside and after the grace window, and never ends the other device")]
    public async Task ReuseAfterRevocation_IsNeverTheft()
    {
        var phone = await LoginAsync();
        var tablet = await LoginAsync();
        await LogoutAsync(phone.Refresh, phone.Access);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var again = await RefreshAsync(phone.Refresh);
            Assert.Equal(HttpStatusCode.Unauthorized, again.Status);
            Assert.Equal("REFRESH_TOKEN_REVOKED", again.Code);
            await Task.Delay(TimeSpan.FromSeconds(2.5)); // second round is after the 2 s window
        }

        Assert.True(await IsLiveAsync(tablet.Refresh));
    }

    [Fact(DisplayName = "Two refreshes of one token at the same time both succeed with different tokens, and the live sessions stay bounded")]
    public async Task ConcurrentRefresh_BothAnswered_NothingExtraSurvivesTheLimit()
    {
        var phone = await LoginAsync();

        var results = await Task.WhenAll(RefreshAsync(phone.Refresh), RefreshAsync(phone.Refresh));

        Assert.All(results, r => Assert.Equal(HttpStatusCode.OK, r.Status));
        Assert.NotEqual(results[0].Session!.Refresh, results[1].Session!.Refresh);
        Assert.InRange(await LiveCountAsync(), 1, 5); // Jwt:MaxActiveSessions default
    }

    [Fact(DisplayName = "Refreshing and signing out at the same time never fails with a server error, and every outcome is a defined one")]
    public async Task RefreshDuringLogout_NeverAServerError()
    {
        var survivors = 0;
        const int rounds = 4; // the in-process limiter allows 10 sign-ins a minute per address
        for (var i = 0; i < rounds; i++)
        {
            var session = await LoginAsync();
            var refreshTask = RefreshAsync(session.Refresh);
            var logoutTask = LogoutAsync(session.Refresh, session.Access);
            var refreshed = await refreshTask;
            var loggedOut = await logoutTask;

            Assert.Equal(HttpStatusCode.NoContent, loggedOut.StatusCode);
            Assert.Contains(refreshed.Status, new[] { HttpStatusCode.OK, HttpStatusCode.Unauthorized });
            if (refreshed.Status == HttpStatusCode.OK && await IsLiveAsync(refreshed.Session!.Refresh)) survivors++;
        }

        // Not asserted: whether the refresh won the race. When it did, the rotated token outlives the sign-out
        // (see the KNOWN DEFECT below); the count is printed so the race is visible in the test log.
        _output.WriteLine($"refresh-vs-logout: {survivors} of {rounds} rounds left a live rotated token after the sign-out");
    }

    // ───────────────────────────── KNOWN DEFECTS (pinned, see the class comment) ─────────────────────────────

    // Correct expectation once fixed: the rotated token T2 is NOT live after a sign-out that presented T1, and refreshing T2 is 401.
    [Fact(DisplayName = "KNOWN DEFECT R-02a: sign-out with the token that was already rotated leaves the rotated token alive")]
    public async Task KnownDefect_LogoutWithTheRotatedAwayToken_LeavesTheNewTokenAlive()
    {
        var first = await LoginAsync();
        var second = (await RefreshAsync(first.Refresh)).Session!; // T1 -> T2
        Assert.NotEqual(first.Refresh, second.Refresh);

        // The page still holds T1 (the refresh answer had not reached it) and signs out with it.
        Assert.Equal(HttpStatusCode.NoContent, (await LogoutAsync(first.Refresh, second.Access)).StatusCode);

        Assert.True(await IsLiveAsync(second.Refresh), "today the session derived from T1 survives its sign-out");
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(second.Refresh)).Status);
    }

    // Correct expectation once fixed: replaying T1 after the sign-out is refused (401) and no live token remains.
    [Fact(DisplayName = "KNOWN DEFECT R-02b: inside the grace window a token rotated before sign-out can mint a new live session after it")]
    public async Task KnownDefect_ReplayInsideGraceAfterLogout_ResurrectsTheSession()
    {
        var first = await LoginAsync();
        var second = (await RefreshAsync(first.Refresh)).Session!; // T1 -> T2
        Assert.Equal(HttpStatusCode.NoContent, (await LogoutAsync(second.Refresh, second.Access)).StatusCode); // signs out with the CURRENT token
        Assert.False(await IsLiveAsync(second.Refresh));

        var replay = await RefreshAsync(first.Refresh); // an old tab / a retry of the lost refresh answer

        Assert.Equal(HttpStatusCode.OK, replay.Status);
        Assert.True(await IsLiveAsync(replay.Session!.Refresh), "today a live session exists after the user signed out");
    }

    // Correct expectation once fixed: logging out one token of a family ends its siblings too.
    [Fact(DisplayName = "KNOWN DEFECT R-02c: sign-out of one of two sibling tokens minted by concurrent refreshes leaves the other alive")]
    public async Task KnownDefect_SiblingTokensOfOneRefresh_SurviveEachOthersLogout()
    {
        var first = await LoginAsync();
        var results = await Task.WhenAll(RefreshAsync(first.Refresh), RefreshAsync(first.Refresh));
        var a = results[0].Session!;
        var b = results[1].Session!;

        Assert.Equal(HttpStatusCode.NoContent, (await LogoutAsync(a.Refresh, a.Access)).StatusCode);

        Assert.False(await IsLiveAsync(a.Refresh));
        Assert.True(await IsLiveAsync(b.Refresh), "today the sibling token (same sign-in, same device) stays live");
    }

    // By design today (reuse of a rotated token after the grace window is treated as theft and ends every session of the
    // user). Pinned because it decides whether one stale tab can sign the user out of every device: a policy to confirm.
    [Fact(DisplayName = "POLICY: a stale rotated token replayed after the grace window ends the user's sessions on every device")]
    public async Task Policy_StaleReplayAfterGrace_EndsEveryDevice()
    {
        var phone = await LoginAsync();
        var tablet = await LoginAsync();
        var second = (await RefreshAsync(phone.Refresh)).Session!; // phone T1 -> T2
        await Task.Delay(TimeSpan.FromSeconds(2.5));

        var replay = await RefreshAsync(phone.Refresh);

        Assert.Equal(HttpStatusCode.Unauthorized, replay.Status);
        Assert.Equal("REFRESH_TOKEN_REUSE_DETECTED", replay.Code);
        Assert.False(await IsLiveAsync(second.Refresh));
        Assert.False(await IsLiveAsync(tablet.Refresh), "the other device is signed out too");
    }

    // ───────────────────────────── R-04, server side: what a sign-out answer does to the browser's cookie ─────────────────────────────

    [Theory(DisplayName = "R-04 (server): every sign-out answer deletes the browser's refresh cookie, whatever token it carried, even none or a dead one")]
    [InlineData("current")]
    [InlineData("dead")]
    [InlineData("unknown")]
    [InlineData("none")]
    public async Task EverySignOutAnswer_DeletesTheRefreshCookie(string kind)
    {
        var session = await LoginAsync();
        string? token = kind switch
        {
            "current" => session.Refresh,
            "dead" => await DeadTokenAsync(),
            "unknown" => "this-token-was-never-issued",
            _ => null
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        if (token is not null) request.Content = JsonContent.Create(new { RefreshToken = token });
        var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var deletion = response.Headers.GetValues("Set-Cookie").Where(c => c.StartsWith("refresh_token=;", StringComparison.Ordinal)).ToList();
        Assert.Single(deletion);
        Assert.Contains("expires=Thu, 01 Jan 1970", deletion[0], StringComparison.OrdinalIgnoreCase);
        // This is why a LATE answer can wipe the cookie of a newer sign-in: the answer cannot know which cookie the
        // browser holds by the time it arrives. Browser behaviour is in e2e/cookie-race (Chromium).
    }

    private async Task<string> DeadTokenAsync()
    {
        var other = await LoginAsync();
        await LogoutAsync(other.Refresh, other.Access);
        return other.Refresh;
    }
}
