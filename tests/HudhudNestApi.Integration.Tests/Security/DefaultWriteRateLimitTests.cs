using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Integration.Tests.TestInfrastructure;
using HudhudNestApi.Security.RateLimiting;

namespace HudhudNestApi.Integration.Tests.Security;

/// <summary>Security audit 2026-12-05, B-03: no authenticated write endpoint is left without a rate-limit policy.</summary>
public sealed class DefaultWriteRateLimitTests : IClassFixture<PhoneAuthWebApplicationFactory>
{
    private readonly PhoneAuthWebApplicationFactory _factory;

    public DefaultWriteRateLimitTests(PhoneAuthWebApplicationFactory factory) => _factory = factory;

    private static readonly string[] Unsafe = ["POST", "PUT", "PATCH", "DELETE"];

    private IEnumerable<RouteEndpoint> WriteEndpoints()
    {
        _ = _factory.CreateClient();
        return _factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>() is { } m
                        && m.HttpMethods.Any(h => Unsafe.Contains(h, StringComparer.OrdinalIgnoreCase)));
    }

    private static string? Policy(Endpoint e)
        => e.Metadata.GetOrderedMetadata<EnableRateLimitingAttribute>().LastOrDefault()?.PolicyName;

    [Fact(DisplayName = "B-03: every authenticated write endpoint has a rate-limit policy")]
    [Trait("Category", "Security")]
    public void Authenticated_writes_all_have_a_policy()
    {
        var unlimited = WriteEndpoints()
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is null)
            .Where(e => e.Metadata.GetMetadata<DisableRateLimitingAttribute>() is null)
            .Where(e => Policy(e) is null)
            .Select(e => e.DisplayName)
            .ToList();

        Assert.Empty(unlimited);
    }

    [Fact(DisplayName = "B-03: endpoints that name their own policy keep it")]
    [Trait("Category", "Security")]
    public void Explicit_policies_are_not_overridden()
    {
        var all = WriteEndpoints().ToList();
        var reviews = all.Single(e => string.Equals(e.RoutePattern.RawText, "api/Reviews", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("reviews", Policy(reviews));
        Assert.Contains(all, e => Policy(e) == DefaultWriteRateLimitConvention.PolicyName);
    }

    [Fact(DisplayName = "B-03: every policy an endpoint names exists in the Redis limiter's table too")]
    [Trait("Category", "Security")]
    public void Every_named_policy_exists_in_the_redis_table()
    {
        var named = WriteEndpoints().Select(Policy).Where(p => p is not null).Distinct().ToList();
        var missing = named.Where(p => !RedisRateLimitingDefaults.Policies.ContainsKey(p!)).ToList();
        Assert.Empty(missing);
    }
}
