using System.Net;
using HudhudNestApi.Integration.Tests.Auth;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Security;

/// <summary>
/// SEO/AI audit S-15 (2026-12-15): every API response carries <c>X-Robots-Tag: noindex</c>, whatever its status,
/// without touching CORS, caching or the other security headers.
/// </summary>
[Collection("AuthPostgres")]
[Trait("Category", "Integration")]
public sealed class ApiRobotsHeaderTests : IAsyncLifetime
{
    private readonly PostgresAuthTestFactory _factory = new();

    public Task InitializeAsync() => _factory.PrepareDatabaseAsync();

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private static void AssertNoindex(HttpResponseMessage response, string what)
    {
        Assert.True(response.Headers.TryGetValues("X-Robots-Tag", out var values), $"{what}: X-Robots-Tag missing ({(int)response.StatusCode})");
        Assert.Equal("noindex", Assert.Single(values!));
        // The pre-existing hardening is untouched.
        Assert.True(response.Headers.Contains("X-Content-Type-Options"), $"{what}: nosniff missing");
        Assert.True(response.Headers.Contains("X-Frame-Options"), $"{what}: X-Frame-Options missing");
    }

    [Theory(DisplayName = "Public, error, auth-protected and health responses all carry X-Robots-Tag: noindex")]
    [InlineData("/health/live", HttpStatusCode.OK)]
    [InlineData("/api/properties?pageSize=1", HttpStatusCode.OK)]
    [InlineData("/api/properties/00000000-0000-0000-0000-000000000000", HttpStatusCode.NotFound)]
    // A validation failure goes through ExceptionHandlingMiddleware, which rewrites the body: the header must survive it.
    [InlineData("/api/properties/geo-search?radiusKm=5", HttpStatusCode.UnprocessableEntity)]
    // The robots.txt of this host answers 401 (authorization fallback) and the header still says noindex.
    [InlineData("/robots.txt", HttpStatusCode.Unauthorized)]
    // An unknown /api route answers 401 today (authorization fallback); that is a separate issue, not changed here.
    [InlineData("/api/this-route-does-not-exist", HttpStatusCode.Unauthorized)]
    public async Task Get_Responses_Carry_Noindex(string path, HttpStatusCode expected)
    {
        using var response = await _factory.CreateClient().GetAsync(path);

        Assert.Equal(expected, response.StatusCode);
        AssertNoindex(response, path);
    }

    [Fact(DisplayName = "A 401 from a protected endpoint carries X-Robots-Tag: noindex")]
    public async Task Unauthorized_Carries_Noindex()
    {
        using var response = await _factory.CreateClient().GetAsync("/api/properties/mine");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        AssertNoindex(response, "401");
    }

    [Fact(DisplayName = "A CORS preflight keeps its CORS answer and also carries noindex")]
    public async Task Preflight_Keeps_Cors_And_Carries_Noindex()
    {
        var withoutOrigin = await _factory.CreateClient().GetAsync("/api/properties?pageSize=1");
        Assert.Equal(HttpStatusCode.OK, withoutOrigin.StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Options, "/api/properties");
        var origin = _factory.Services.GetRequiredService<IConfiguration>()
            .GetSection("Cors:AllowedOrigins").Get<string[]>()?.FirstOrDefault() ?? "https://hudhudnest.com";
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "GET");
        using var response = await _factory.CreateClient().SendAsync(request);

        Assert.True(response.IsSuccessStatusCode, $"preflight {(int)response.StatusCode}");
        Assert.True(response.Headers.Contains("Access-Control-Allow-Origin"), "CORS allow-origin lost");
        AssertNoindex(response, "OPTIONS");
    }
}
