using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Auth;

/// <summary>
/// What happens to the refresh_token cookie that a browser keeps after its session died on the server, with the real
/// CSRF middleware switched on (as in production: CookieCsrf:Enabled=true, ProtectAnonymousUnsafeEndpoints=false), on a
/// real PostgreSQL.
///
/// Why this file exists: the R-04 design review proposes that POST /api/auth/logout stops sending the Set-Cookie that
/// deletes the cookie (a late answer to an old logout would otherwise delete a NEWER sign-in's cookie). Before that is
/// adopted these tests state, with evidence, which other mechanism removes a dead cookie and what a browser that still
/// holds one can and cannot do. The cookie jar itself is not simulated: every request carries its cookies by hand
/// (HandleCookies = false), so "the browser did not apply the deletion" is modelled by simply sending the old value.
///
/// Everything is synthetic: a seeded throw-away account, no real token, no network.
/// </summary>
[Collection("AuthPostgres")]
[Trait("Category", "Integration")]
[Trait("Feature", "Auth")]
public sealed class DeadRefreshCookieCleanupPostgresTests : IAsyncLifetime
{
    private const string Password = "StrongPass!123"; // SeedUserAsync's fixed throw-away password

    private readonly PostgresAuthTestFactory _database = new();
    private readonly string _marker = $"dc{Guid.NewGuid():N}";
    private WebApplicationFactory<Program>? _app;
    private HttpClient? _client;
    private string _email = null!;

    public async Task InitializeAsync()
    {
        await _database.PrepareDatabaseAsync();
        _email = $"{_marker}@test.local";
        await _database.SeedUserAsync(_email);
        Build(new Dictionary<string, string?>());
    }

    public Task DisposeAsync()
    {
        _client?.Dispose();
        _app?.Dispose();
        _database.Dispose();
        return Task.CompletedTask;
    }

    private HttpClient Client => _client!;

    private void Build(Dictionary<string, string?> extra)
    {
        _client?.Dispose();
        _app?.Dispose();
        _app = _database.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, config) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["CookieCsrf:Enabled"] = "true",
                ["CookieCsrf:AuthenticationCookieName"] = "refresh_token",
                ["CookieCsrf:ProtectAnonymousUnsafeEndpoints"] = "false",
            };
            foreach (var pair in extra) settings[pair.Key] = pair.Value;
            config.AddInMemoryCollection(settings);
        }));
        _client = _app.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
    }

    private static string CookieValue(HttpResponseMessage response, string name) =>
        Uri.UnescapeDataString(response.Headers.GetValues("Set-Cookie")
            .First(c => c.StartsWith(name + "=", StringComparison.Ordinal))
            .Split(';')[0][(name.Length + 1)..]);

    private static bool IsDeletion(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues("Set-Cookie", out var values) &&
        values.Any(c => c.StartsWith(name + "=;", StringComparison.Ordinal) &&
                        c.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase));

    private static async Task<JsonElement> Json(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private sealed record Session(string Access, string Refresh);

    /// <summary>A fresh sign-in from a browser that holds no refresh cookie (so no anti-forgery token is demanded).</summary>
    private async Task<Session> LoginAsync()
    {
        using var response = await Client.PostAsJsonAsync("/api/auth/login", new { email = _email, password = Password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return new Session((await Json(response)).GetProperty("accessToken").GetString()!, CookieValue(response, "refresh_token"));
    }

    /// <summary>What the SPA's CsrfTokenService does: anonymous GET, keep the two cookies and the request token.</summary>
    private async Task<(string CookiePairs, string Token)> FetchCsrfAsync()
    {
        using var response = await Client.GetAsync("/api/security/csrf-token");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var pairs = string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(h => h.Split(';', 2)[0]));
        return (pairs, (await Json(response)).GetProperty("csrfToken").GetString()!);
    }

    private async Task<HttpResponseMessage> PostAsync(string url, object body, string? cookies, string? csrfHeader, string? bearer = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        if (cookies is not null) request.Headers.Add("Cookie", cookies);
        if (csrfHeader is not null) request.Headers.Add("X-XSRF-TOKEN", csrfHeader);
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return await Client.SendAsync(request);
    }

    /// <summary>A sign-out as the browser sends it (token in the cookie, Bearer still valid so no CSRF is needed).</summary>
    private async Task LogoutAsync(Session session)
    {
        using var response = await PostAsync("/api/auth/logout", new { }, $"refresh_token={Uri.EscapeDataString(session.Refresh)}", null, session.Access);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    // ─────────── the paths that remove a dead cookie WITHOUT the logout answer deleting it ───────────

    [Theory(DisplayName = "A refresh with a dead cookie (signed out / superseded / unknown) is answered 401 AND deletes both cookies, then an anonymous login works without any token")]
    [InlineData("signed-out", "REFRESH_TOKEN_REVOKED")]
    [InlineData("superseded", "REFRESH_TOKEN_SUPERSEDED")]
    [InlineData("unknown", "REFRESH_TOKEN_EXPIRED")]
    public async Task RefreshWithADeadCookie_DeletesBothCookies_AndLoginWorksAfterwards(string kind, string expectedCode)
    {
        string dead;
        switch (kind)
        {
            case "signed-out":
                var session = await LoginAsync();
                await LogoutAsync(session);
                dead = session.Refresh;
                break;
            case "superseded":
                Build(new Dictionary<string, string?> { ["Jwt:MaxActiveSessions"] = "1" });
                dead = (await LoginAsync()).Refresh;
                await LoginAsync(); // a second device pushes the first one out
                break;
            default:
                dead = "not-a-token-the-server-ever-issued";
                break;
        }

        // Exactly what restoreSession does at start-up when the session hint says "yes": token first, then refresh.
        var (csrfCookies, csrf) = await FetchCsrfAsync();
        using var refresh = await PostAsync("/api/auth/refresh", new { }, $"{csrfCookies}; refresh_token={Uri.EscapeDataString(dead)}", csrf);

        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
        Assert.Equal(expectedCode, (await Json(refresh)).GetProperty("errorCode").GetString());
        Assert.True(IsDeletion(refresh, "refresh_token"), "the failed refresh must delete the dead refresh cookie");
        Assert.True(IsDeletion(refresh, "hn_session"), "the failed refresh must delete the readable marker cookie too");

        // The browser applied the deletion: it now holds no refresh cookie, so no anti-forgery token is demanded.
        using var login = await PostAsync("/api/auth/login", new { email = _email, password = Password }, cookies: null, csrfHeader: null);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    // ─────────── what a browser that KEEPS the dead cookie (no deletion applied by the logout answer) runs into ───────────

    [Fact(DisplayName = "DEPENDENCY: a dead cookie that is still in the browser makes the anonymous login 403 CSRF_VALIDATION_FAILED unless the request carries an anti-forgery token")]
    public async Task DeadCookieStillInTheBrowser_AnonymousLogin_NeedsAnAntiForgeryToken()
    {
        var session = await LoginAsync();
        await LogoutAsync(session);
        var dead = $"refresh_token={Uri.EscapeDataString(session.Refresh)}";

        // The state after "sign out" if the logout answer did not delete the cookie and the app (hint = "no") never
        // asks the server again: the cookie is still sent, to every /api/auth request, as long as it lives (30 days).
        using var withoutToken = await PostAsync("/api/auth/login", new { email = _email, password = Password }, dead, csrfHeader: null);
        Assert.Equal(HttpStatusCode.Forbidden, withoutToken.StatusCode);
        Assert.Equal("CSRF_VALIDATION_FAILED", (await Json(withoutToken)).GetProperty("code").GetString());

        // The same applies to the other anonymous unsafe calls under /api/auth, not only to login.
        using var forgot = await PostAsync("/api/auth/forgot-password", new { email = _email }, dead, csrfHeader: null);
        Assert.Equal(HttpStatusCode.Forbidden, forgot.StatusCode);

        // With a freshly fetched token the very same request succeeds, and the answer REPLACES the dead cookie.
        var (csrfCookies, csrf) = await FetchCsrfAsync();
        using var withToken = await PostAsync("/api/auth/login", new { email = _email, password = Password }, $"{csrfCookies}; {dead}", csrf);
        Assert.Equal(HttpStatusCode.OK, withToken.StatusCode);
        Assert.NotEqual(session.Refresh, CookieValue(withToken, "refresh_token"));
    }

    [Fact(DisplayName = "A dead cookie that is NOT deleted by the logout answer does not hurt a newer session: the newer cookie refreshes normally")]
    public async Task OtherDevicesSession_IsUnaffected_ByTheDeadCookieOfTheSignedOutOne()
    {
        var phone = await LoginAsync();
        var tablet = await LoginAsync();
        await LogoutAsync(phone);

        var (csrfCookies, csrf) = await FetchCsrfAsync();
        using var refresh = await PostAsync("/api/auth/refresh", new { }, $"{csrfCookies}; refresh_token={Uri.EscapeDataString(tablet.Refresh)}", csrf);

        Assert.Equal(HttpStatusCode.OK, refresh.StatusCode);
        Assert.False(IsDeletion(refresh, "refresh_token"));
    }
}
