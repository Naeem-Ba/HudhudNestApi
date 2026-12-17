using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using HudhudNestApi.Security;

namespace HudhudNestApi.Integration.Tests.Security;

/// <summary>Launch audit A4-001: the auth proxy's client IP is trusted only with the shared secret.</summary>
public sealed class EdgeClientIpMiddlewareTests
{
    private const string Secret = "0123456789abcdef0123456789abcdef-launch";
    private static readonly IPAddress ProxyIp = IPAddress.Parse("198.51.100.10");

    private static async Task<HttpContext> RunAsync(string? configuredSecret, string? clientIp, string? presentedSecret)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["EdgeProxy:SharedSecret"] = configuredSecret })
            .Build();

        HttpContext? seen = null;
        var middleware = new EdgeClientIpMiddleware(
            ctx => { seen = ctx; return Task.CompletedTask; },
            config,
            NullLogger<EdgeClientIpMiddleware>.Instance);

        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = ProxyIp;
        if (clientIp is not null) context.Request.Headers[EdgeClientIpMiddleware.ClientIpHeader] = clientIp;
        if (presentedSecret is not null) context.Request.Headers[EdgeClientIpMiddleware.EdgeSecretHeader] = presentedSecret;

        await middleware.InvokeAsync(context);
        return seen!;
    }

    [Fact]
    public async Task Matching_secret_sets_the_visitor_ip()
    {
        var ctx = await RunAsync(Secret, "203.0.113.7", Secret);

        Assert.Equal(IPAddress.Parse("203.0.113.7"), ctx.Connection.RemoteIpAddress);
    }

    [Theory]
    [InlineData(Secret, "203.0.113.7", "wrong-secret-wrong-secret-wrong-secret")]
    [InlineData(Secret, "203.0.113.7", null)]
    [InlineData(null, "203.0.113.7", Secret)]
    [InlineData("too-short", "203.0.113.7", "too-short")]
    [InlineData(Secret, "not-an-ip", Secret)]
    public async Task Anything_else_keeps_the_connection_ip(string? configured, string? ip, string? presented)
    {
        var ctx = await RunAsync(configured, ip, presented);

        Assert.Equal(ProxyIp, ctx.Connection.RemoteIpAddress);
    }

    [Fact]
    public async Task Both_headers_are_removed_before_the_rest_of_the_pipeline()
    {
        var ctx = await RunAsync(Secret, "203.0.113.7", Secret);

        Assert.False(ctx.Request.Headers.ContainsKey(EdgeClientIpMiddleware.ClientIpHeader));
        Assert.False(ctx.Request.Headers.ContainsKey(EdgeClientIpMiddleware.EdgeSecretHeader));
    }

    [Theory(DisplayName = "An empty or blank secret on both sides never counts as a match")]
    [InlineData("", "203.0.113.7", "")]
    [InlineData("   ", "203.0.113.7", "   ")]
    [InlineData(null, "203.0.113.7", "")]
    [Trait("Category", "Integration")]
    public async Task Empty_secrets_never_match(string? configured, string? ip, string? presented)
    {
        var ctx = await RunAsync(configured, ip, presented);

        Assert.Equal(ProxyIp, ctx.Connection.RemoteIpAddress);
    }

    [Fact(DisplayName = "With no secret configured a spoofed client-IP header is ignored and stripped")]
    [Trait("Category", "Integration")]
    public async Task No_secret_ignores_and_strips_a_spoofed_ip()
    {
        var ctx = await RunAsync(null, "203.0.113.7", Secret);

        Assert.Equal(ProxyIp, ctx.Connection.RemoteIpAddress);
        Assert.False(ctx.Request.Headers.ContainsKey(EdgeClientIpMiddleware.ClientIpHeader));
        Assert.False(ctx.Request.Headers.ContainsKey(EdgeClientIpMiddleware.EdgeSecretHeader));
    }

    [Fact(DisplayName = "A secret that differs only in its last character is rejected")]
    [Trait("Category", "Integration")]
    public async Task Near_miss_secret_is_rejected()
    {
        var ctx = await RunAsync(Secret, "203.0.113.7", Secret[..^1] + "X");

        Assert.Equal(ProxyIp, ctx.Connection.RemoteIpAddress);
    }

    [Fact(DisplayName = "An IPv6 visitor address is accepted with the right secret")]
    [Trait("Category", "Integration")]
    public async Task Ipv6_visitor_is_accepted()
    {
        var ctx = await RunAsync(Secret, "2001:db8::7", Secret);

        Assert.Equal(IPAddress.Parse("2001:db8::7"), ctx.Connection.RemoteIpAddress);
    }

    [Theory(DisplayName = "IsUsableSecret mirrors what the middleware trusts")]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("too-short", false)]
    [InlineData(Secret, true)]
    [Trait("Category", "Integration")]
    public void IsUsableSecret_Decides(string? secret, bool expected) =>
        Assert.Equal(expected, EdgeClientIpMiddleware.IsUsableSecret(secret));
}
