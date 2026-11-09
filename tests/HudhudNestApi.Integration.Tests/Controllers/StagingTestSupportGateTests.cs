using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Json;
using HudhudNestApi.Integration.Tests.Messaging;

namespace HudhudNestApi.Integration.Tests.Controllers;

/// <summary>
/// QA Phase 27, P27-D01: outside Staging the cleanup route must answer 404 whatever the body is. Before the
/// fix an empty or partial body produced a 400 that named the request fields and so confirmed the route.
/// </summary>
public sealed class StagingTestSupportGateTests : IClassFixture<MessagingApiTestFactory>
{
    private readonly MessagingApiTestFactory _factory;

    public StagingTestSupportGateTests(MessagingApiTestFactory factory) => _factory = factory;

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"runId\":\"short\"}")]
    [InlineData("{\"runId\":\"abcdefgh-1234\",\"userIds\":[],\"propertyIds\":[]}")]
    public async Task Cleanup_is_not_found_outside_staging_whatever_the_body(string json)
    {
        using var client = _factory.CreateClient();
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");

        var response = await client.PostAsync("/api/staging-test-support/cleanup", content);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("RunId", body);
        Assert.DoesNotContain("UserIds", body);
    }

    [Fact]
    public async Task Cleanup_with_a_secret_header_is_still_not_found_outside_staging()
    {
        using var client = _factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/staging-test-support/cleanup")
        {
            Content = JsonContent.Create(new { runId = "abcdefgh-1234", userIds = Array.Empty<Guid>(), propertyIds = Array.Empty<Guid>() })
        };
        request.Headers.Add("X-Staging-Smoke-Secret", "anything");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}

/// <summary>Positive controls for the same gate: Staging automation with the right secret is let through.</summary>
public sealed class StagingTestSupportGateFilterTests
{
    private static Microsoft.AspNetCore.Mvc.Filters.IResourceFilter CreateFilter(string environmentName, bool enabled)
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Staging:TestSupport:Enabled"] = enabled.ToString(),
                ["Staging:TestSupport:CleanupSecret"] = "correct-secret"
            })
            .Build();
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection()
            .AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(configuration)
            .AddSingleton<Microsoft.Extensions.Hosting.IHostEnvironment>(
                new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = environmentName })
            .BuildServiceProvider();
        return (Microsoft.AspNetCore.Mvc.Filters.IResourceFilter)new HudhudNestApi.Security.Staging.StagingTestSupportGateAttribute()
            .CreateInstance(services);
    }

    private static Microsoft.AspNetCore.Mvc.Filters.ResourceExecutingContext Context(string? secret)
    {
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        if (secret is not null) http.Request.Headers["X-Staging-Smoke-Secret"] = secret;
        var actionContext = new Microsoft.AspNetCore.Mvc.ActionContext(
            http,
            new Microsoft.AspNetCore.Routing.RouteData(),
            new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        return new Microsoft.AspNetCore.Mvc.Filters.ResourceExecutingContext(
            actionContext,
            new List<Microsoft.AspNetCore.Mvc.Filters.IFilterMetadata>(),
            new List<Microsoft.AspNetCore.Mvc.ModelBinding.IValueProviderFactory>());
    }

    [Fact]
    public void Staging_with_the_right_secret_passes_the_gate()
    {
        var context = Context("correct-secret");
        CreateFilter("Staging", enabled: true).OnResourceExecuting(context);
        Assert.Null(context.Result);
    }

    [Theory]
    [InlineData("Staging", true, "wrong-secret")]
    [InlineData("Staging", true, null)]
    [InlineData("Staging", false, "correct-secret")]
    [InlineData("Production", true, "correct-secret")]
    public void Everything_else_is_stopped_with_404(string environmentName, bool enabled, string? secret)
    {
        var context = Context(secret);
        CreateFilter(environmentName, enabled).OnResourceExecuting(context);
        Assert.IsType<Microsoft.AspNetCore.Mvc.NotFoundResult>(context.Result);
    }
}
