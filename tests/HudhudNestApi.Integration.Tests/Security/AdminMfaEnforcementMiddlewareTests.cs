using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Common.Security;
using HudhudNestApi.Security;
using HudhudNestApi.Security.AdminMfa;

namespace HudhudNestApi.Integration.Tests.Security;

/// <summary>Security audit 2026-12-05, B-01: administrative endpoints need the mfa claim once enforcement is on.</summary>
public sealed class AdminMfaEnforcementMiddlewareTests
{
    private sealed class OptionsStub(AdminMfaMode mode) : IOptionsMonitor<AdminMfaOptions>
    {
        public AdminMfaOptions CurrentValue { get; } = new() { Mode = mode };
        public AdminMfaOptions Get(string? name) => CurrentValue;
        public IDisposable? OnChange(Action<AdminMfaOptions, string?> listener) => null;
    }

    private static async Task<(bool reachedNext, int status)> RunAsync(
        AdminMfaMode mode, bool authenticated, bool mfaClaim, params object[] metadata)
    {
        var reached = false;
        var middleware = new AdminMfaEnforcementMiddleware(
            _ => { reached = true; return Task.CompletedTask; },
            new OptionsStub(mode),
            NullLogger<AdminMfaEnforcementMiddleware>.Instance);

        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()) };
        if (mfaClaim) claims.Add(new Claim(CustomClaimTypes.MfaVerified, "1"));
        context.User = authenticated
            ? new ClaimsPrincipal(new ClaimsIdentity(claims, "test"))
            : new ClaimsPrincipal(new ClaimsIdentity());
        context.SetEndpoint(new Endpoint(_ => Task.CompletedTask, new EndpointMetadataCollection(metadata), "test"));

        await middleware.InvokeAsync(context);
        return (reached, context.Response.StatusCode);
    }

    private static readonly AuthorizeAttribute AdminOnly = new() { Roles = "Admin" };

    [Fact]
    public async Task Off_never_blocks()
    {
        var (reached, _) = await RunAsync(AdminMfaMode.Off, true, false, AdminOnly);
        Assert.True(reached);
    }

    [Fact]
    public async Task Observe_lets_the_call_through()
    {
        var (reached, _) = await RunAsync(AdminMfaMode.Observe, true, false, AdminOnly);
        Assert.True(reached);
    }

    [Fact]
    public async Task Enforce_blocks_an_admin_endpoint_without_the_claim()
    {
        var (reached, status) = await RunAsync(AdminMfaMode.Enforce, true, false, AdminOnly);
        Assert.False(reached);
        Assert.Equal(StatusCodes.Status403Forbidden, status);
    }

    [Fact]
    public async Task Enforce_allows_an_admin_endpoint_with_the_claim()
    {
        var (reached, _) = await RunAsync(AdminMfaMode.Enforce, true, true, AdminOnly);
        Assert.True(reached);
    }

    [Theory]
    [InlineData(PaymentPolicies.Read)]
    [InlineData(PaymentPolicies.Manage)]
    public async Task Enforce_blocks_the_payment_policies_too(string policy)
    {
        var (reached, status) = await RunAsync(AdminMfaMode.Enforce, true, false, new AuthorizeAttribute(policy));
        Assert.False(reached);
        Assert.Equal(StatusCodes.Status403Forbidden, status);
    }

    [Fact]
    public async Task Enforce_leaves_ordinary_endpoints_alone()
    {
        var (plain, _) = await RunAsync(AdminMfaMode.Enforce, true, false, new AuthorizeAttribute());
        var (mixedRoles, _) = await RunAsync(AdminMfaMode.Enforce, true, false, new AuthorizeAttribute { Roles = "Admin,Agent" });
        var (anonymousEndpoint, _) = await RunAsync(AdminMfaMode.Enforce, true, false, new AllowAnonymousAttribute());
        Assert.True(plain);
        Assert.True(mixedRoles);
        Assert.True(anonymousEndpoint);
    }

    [Fact]
    public async Task Enforce_never_blocks_the_enrolment_endpoints()
    {
        var (reached, _) = await RunAsync(AdminMfaMode.Enforce, true, false, AdminOnly, new AllowWithoutAdminMfaAttribute());
        Assert.True(reached);
    }

    [Fact]
    public async Task Unauthenticated_requests_are_left_to_authorization()
    {
        var (reached, _) = await RunAsync(AdminMfaMode.Enforce, false, false, AdminOnly);
        Assert.True(reached);
    }
}
