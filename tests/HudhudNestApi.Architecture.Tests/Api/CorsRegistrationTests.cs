using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using HudhudNestApi.Configuration;

namespace HudhudNestApi.Architecture.Tests.Api;

public sealed class CorsRegistrationTests
{
    [Fact(DisplayName = "Cors:AllowedOriginPatterns matches a Netlify deploy-preview origin")]
    public void AllowedOriginPatterns_Matches_DeployPreviewOrigin()
    {
        var policy = BuildDefaultPolicy(
            allowedOrigins: new[] { "https://hudhudnest.com" },
            allowedOriginPatterns: new[] { @"^https://deploy-preview-\d+--hudhudnest\.netlify\.app$" });

        Assert.True(policy.IsOriginAllowed("https://deploy-preview-101--hudhudnest.netlify.app"));
    }

    [Fact(DisplayName = "Cors:AllowedOriginPatterns still rejects an unrelated origin")]
    public void AllowedOriginPatterns_Rejects_UnrelatedOrigin()
    {
        var policy = BuildDefaultPolicy(
            allowedOrigins: new[] { "https://hudhudnest.com" },
            allowedOriginPatterns: new[] { @"^https://deploy-preview-\d+--hudhudnest\.netlify\.app$" });

        Assert.False(policy.IsOriginAllowed("https://evil.example.com"));
    }

    [Fact(DisplayName = "Cors:AllowedOriginPatterns still allows the exact configured origin")]
    public void AllowedOriginPatterns_StillAllows_ExactConfiguredOrigin()
    {
        var policy = BuildDefaultPolicy(
            allowedOrigins: new[] { "https://hudhudnest.com" },
            allowedOriginPatterns: new[] { @"^https://deploy-preview-\d+--hudhudnest\.netlify\.app$" });

        Assert.True(policy.IsOriginAllowed("https://hudhudnest.com"));
    }

    [Fact(DisplayName = "A pattern written without ^ and $ still has to match the whole origin")]
    public void UnanchoredPattern_RejectsOriginWithTrailingOrLeadingText()
    {
        // The real patterns live in the hosting dashboard; one typed without anchors used to accept
        // the attacker-controlled origins below on a credentialed policy.
        var policy = BuildDefaultPolicy(
            allowedOrigins: new[] { "https://hudhudnest.com" },
            allowedOriginPatterns: new[] { @"https://deploy-preview-\d+--hudhudnest\.netlify\.app" });

        Assert.True(policy.IsOriginAllowed("https://deploy-preview-101--hudhudnest.netlify.app"));
        Assert.False(policy.IsOriginAllowed("https://deploy-preview-101--hudhudnest.netlify.app.evil.example"));
        Assert.False(policy.IsOriginAllowed("https://evil.example/https://deploy-preview-1--hudhudnest.netlify.app"));
    }

    [Fact(DisplayName = "A pattern with alternation is anchored as a whole, not per branch")]
    public void AlternationPattern_IsAnchoredAsAWhole()
    {
        var policy = BuildDefaultPolicy(
            allowedOrigins: new[] { "https://hudhudnest.com" },
            allowedOriginPatterns: new[] { @"https://a\.example|https://b\.example" });

        Assert.True(policy.IsOriginAllowed("https://a.example"));
        Assert.True(policy.IsOriginAllowed("https://b.example"));
        Assert.False(policy.IsOriginAllowed("https://a.example.evil.example"));
        Assert.False(policy.IsOriginAllowed("https://evil.example/https://b.example"));
    }

    [Fact(DisplayName = "Without Cors:AllowedOriginPatterns, only the exact configured origin is allowed")]
    public void NoPatternsConfigured_OnlyExactOriginAllowed()
    {
        var policy = BuildDefaultPolicy(
            allowedOrigins: new[] { "https://hudhudnest.com" },
            allowedOriginPatterns: Array.Empty<string>());

        Assert.False(policy.IsOriginAllowed("https://deploy-preview-101--hudhudnest.netlify.app"));
    }

    [Fact(DisplayName = "With neither AllowedOrigins nor AllowedOriginPatterns configured, falls back to AllowAnyOrigin in Testing/CI")]
    public void NoOriginsAndNoPatternsConfigured_FallsBackToAllowAnyOrigin()
    {
        var policy = BuildDefaultPolicy(
            allowedOrigins: Array.Empty<string>(),
            allowedOriginPatterns: Array.Empty<string>(),
            isTestingOrCi: true);

        Assert.True(policy.AllowAnyOrigin);
    }

    [Fact(DisplayName = "The request id and Retry-After are readable by the browser (QA Phase 21, P21-D08)")]
    public void Policy_ExposesCorrelationIdAndRetryAfter()
    {
        var policy = BuildDefaultPolicy(
            allowedOrigins: new[] { "https://hudhudnest.com" },
            allowedOriginPatterns: Array.Empty<string>());

        Assert.Contains("X-Correlation-ID", policy.ExposedHeaders);
        Assert.Contains("Retry-After", policy.ExposedHeaders);
    }

    private static CorsPolicy BuildDefaultPolicy(
        string[] allowedOrigins,
        string[] allowedOriginPatterns,
        bool isTestingOrCi = false)
    {
        var settings = new Dictionary<string, string?>();
        for (var i = 0; i < allowedOrigins.Length; i++)
        {
            settings[$"Cors:AllowedOrigins:{i}"] = allowedOrigins[i];
        }

        for (var i = 0; i < allowedOriginPatterns.Length; i++)
        {
            settings[$"Cors:AllowedOriginPatterns:{i}"] = allowedOriginPatterns[i];
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        var services = new ServiceCollection();
        services.AddHudhudNestApiCors(configuration, new TestHostEnvironment(), isTestingOrCi);

        using var provider = services.BuildServiceProvider();
        var policy = provider.GetRequiredService<IOptions<CorsOptions>>().Value.GetPolicy("DefaultCors");

        Assert.NotNull(policy);
        return policy!;
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } =
            "Staging";

        public string ApplicationName { get; set; } =
            "HudhudNestApi.Architecture.Tests";

        public string ContentRootPath { get; set; } =
            Directory.GetCurrentDirectory();

        public IFileProvider ContentRootFileProvider { get; set; } =
            new NullFileProvider();
    }
}
