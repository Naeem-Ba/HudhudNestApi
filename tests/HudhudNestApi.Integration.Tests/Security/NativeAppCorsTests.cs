using System.Net;
using HudhudNestApi.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace HudhudNestApi.Integration.Tests.Security;

/// <summary>
/// Audit 2026-12-17: the Capacitor app calls the API directly and with credentials (capacitor.config.ts has no CapacitorHttp;
/// auth-api-base-url.ts keeps the real backend URL on native). Its WebView origin is https://localhost on Android and
/// capacitor://localhost on iOS, so both must be in the production allow-list, as exact strings and never as a wildcard.
/// A real loopback Kestrel answers real preflight requests with the production policy code.
/// </summary>
public sealed class NativeAppCorsTests : IAsyncLifetime
{
    private static readonly string[] ProductionOrigins =
    [
        "https://hudhudnest.com", "https://www.hudhudnest.com", "https://localhost", "capacitor://localhost"
    ];

    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, o => o.Protocols = HttpProtocols.Http1));
        builder.Configuration.AddInMemoryCollection(ProductionOrigins
            .Select((origin, index) => new KeyValuePair<string, string?>($"Cors:AllowedOrigins:{index}", origin)));
        builder.Services.AddHudhudNestApiCors(builder.Configuration, builder.Environment, isTestingOrCi: false);

        _app = builder.Build();
        _app.UseCors("DefaultCors");
        _app.MapGet("/ping", () => "pong");
        await _app.StartAsync();

        var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _client = new HttpClient { BaseAddress = new Uri(address) };
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private Task<HttpResponseMessage> Preflight(string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, "/ping");
        request.Headers.TryAddWithoutValidation("Origin", origin);
        request.Headers.TryAddWithoutValidation("Access-Control-Request-Method", "POST");
        request.Headers.TryAddWithoutValidation("Access-Control-Request-Headers", "authorization,content-type,x-csrf-token");
        return _client.SendAsync(request);
    }

    [Theory(DisplayName = "The native app origins and the site get a credentialed answer to a preflight with Authorization")]
    [InlineData("https://localhost")]
    [InlineData("capacitor://localhost")]
    [InlineData("https://hudhudnest.com")]
    [Trait("Category", "Integration")]
    public async Task AllowedOrigin_IsAllowedWithCredentials(string origin)
    {
        var response = await Preflight(origin);

        Assert.Equal(origin, response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("true", response.Headers.GetValues("Access-Control-Allow-Credentials").Single());
        var allowedHeaders = string.Join(",", response.Headers.GetValues("Access-Control-Allow-Headers"));
        Assert.Contains("authorization", allowedHeaders, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("content-type", allowedHeaders, StringComparison.OrdinalIgnoreCase);
    }

    [Theory(DisplayName = "Look-alike and untrusted origins get no CORS headers (no wildcard, no suffix match)")]
    [InlineData("https://evil.example")]
    [InlineData("http://localhost")]
    [InlineData("https://localhost:4200")]
    [InlineData("capacitor://localhost.evil.example")]
    [InlineData("https://localhost.evil.example")]
    [InlineData("null")]
    [Trait("Category", "Integration")]
    public async Task UntrustedOrigin_IsNotAllowed(string origin)
    {
        var response = await Preflight(origin);

        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"), $"{origin} must not be allowed");
        Assert.False(response.Headers.Contains("Access-Control-Allow-Credentials"));
    }

    [Fact(DisplayName = "deploy/api.env.example lists both native origins as exact entries")]
    [Trait("Category", "Integration")]
    public void ProductionTemplate_ListsTheNativeOrigins()
    {
        var path = Path.Combine(FindRepositoryRoot(), "deploy", "api.env.example");
        var values = File.ReadAllLines(path)
            .Where(line => line.StartsWith("Cors__AllowedOrigins__", StringComparison.Ordinal))
            .Select(line => line[(line.IndexOf('=') + 1)..].Trim())
            .ToArray();

        Assert.Contains("https://localhost", values);
        Assert.Contains("capacitor://localhost", values);
        Assert.DoesNotContain("*", values);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "HudhudNestApi.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
