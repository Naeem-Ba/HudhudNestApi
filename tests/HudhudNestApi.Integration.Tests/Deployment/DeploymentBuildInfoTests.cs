using HudhudNestApi.Configuration;

namespace HudhudNestApi.Integration.Tests.Deployment;

/// <summary>
/// Audit 2026-12-17: /api/operational/version answered "unknown" on the VPS. The commit now comes from the image
/// (HUDHUDNEST_BUILD_COMMIT, baked at build time), never from a value an operator has to remember to set.
/// </summary>
public sealed class DeploymentBuildInfoTests
{
    private const string ImageSha = "0123456789abcdef0123456789abcdef01234567";
    private const string OtherSha = "fedcba9876543210fedcba9876543210fedcba98";
    private static readonly string Digest = "sha256:" + new string('a', 64);

    private static Func<string, string?> Env(params (string Key, string Value)[] values) =>
        key => values.Where(v => v.Key == key).Select(v => v.Value).FirstOrDefault();

    [Fact(DisplayName = "The commit baked into the image wins and is reported with its source")]
    [Trait("Category", "Integration")]
    public void ImageCommit_IsPreferred()
    {
        var result = DeploymentBuildInfo.Resolve(OtherSha, Env(("HUDHUDNEST_BUILD_COMMIT", ImageSha.ToUpperInvariant())));

        Assert.Equal(ImageSha, result.CommitSha);
        Assert.Equal("image", result.CommitShaSource);
        Assert.True(result.ConfigDisagreesWithImage);
    }

    [Fact(DisplayName = "A configured value that matches the image is not flagged")]
    [Trait("Category", "Integration")]
    public void MatchingConfig_IsNotFlagged()
    {
        var result = DeploymentBuildInfo.Resolve(ImageSha, Env(("HUDHUDNEST_BUILD_COMMIT", ImageSha)));

        Assert.False(result.ConfigDisagreesWithImage);
    }

    [Fact(DisplayName = "Without image metadata the configured value is used (local, CI and compose runs)")]
    [Trait("Category", "Integration")]
    public void NoImageMetadata_UsesConfig()
    {
        var result = DeploymentBuildInfo.Resolve("local-smoke", Env());

        Assert.Equal("local-smoke", result.CommitSha);
        Assert.Equal("config", result.CommitShaSource);
    }

    [Theory(DisplayName = "An empty or placeholder image value is ignored, never reported as a version")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-sha")]
    [InlineData("0123456")]
    [Trait("Category", "Integration")]
    public void InvalidImageValue_IsIgnored(string baked)
    {
        var result = DeploymentBuildInfo.Resolve(null, Env(("HUDHUDNEST_BUILD_COMMIT", baked)));

        Assert.Equal("unknown", result.CommitSha);
        Assert.Equal("none", result.CommitShaSource);
    }

    [Fact(DisplayName = "The .env.example placeholder is not a version")]
    [Trait("Category", "Integration")]
    public void ConfigPlaceholder_IsIgnored()
    {
        var result = DeploymentBuildInfo.Resolve("REPLACE_WITH_DEPLOYED_GIT_SHA", Env());

        Assert.Equal("unknown", result.CommitSha);
        Assert.Equal("none", result.CommitShaSource);
    }

    [Fact(DisplayName = "RENDER_GIT_COMMIT counts only when the process really runs on Render")]
    [Trait("Category", "Integration")]
    public void RenderCommit_OnlyOnRender()
    {
        Assert.Equal("none", DeploymentBuildInfo.Resolve(null, Env(("RENDER_GIT_COMMIT", ImageSha))).CommitShaSource);

        var onRender = DeploymentBuildInfo.Resolve(null, Env(("RENDER", "true"), ("RENDER_GIT_COMMIT", ImageSha)));
        Assert.Equal(ImageSha, onRender.CommitSha);
        Assert.Equal("render", onRender.CommitShaSource);
    }

    [Fact(DisplayName = "On Render the platform's commit outranks a stale hand-set Deployment__CommitSha (Staging gate, 2026-12-18)")]
    [Trait("Category", "Integration")]
    public void Render_OutranksAStaleConfiguredValue()
    {
        // The Staging service still carried a commit typed in by hand months ago while Render built a newer one.
        var result = DeploymentBuildInfo.Resolve(OtherSha, Env(("RENDER", "true"), ("RENDER_GIT_COMMIT", ImageSha)));
        Assert.Equal(ImageSha, result.CommitSha);
        Assert.Equal("render", result.CommitShaSource);

        // Off Render (local, CI, compose) the configured value is still used.
        Assert.Equal("config", DeploymentBuildInfo.Resolve(OtherSha, Env(("RENDER_GIT_COMMIT", ImageSha))).CommitShaSource);

        // The image stays the strongest source, also on Render.
        var baked = DeploymentBuildInfo.Resolve(OtherSha, Env(("HUDHUDNEST_BUILD_COMMIT", ImageSha), ("RENDER", "true"), ("RENDER_GIT_COMMIT", OtherSha)));
        Assert.Equal("image", baked.CommitShaSource);
    }

    [Fact(DisplayName = "Nothing known answers unknown with no source")]
    [Trait("Category", "Integration")]
    public void Nothing_IsUnknown()
    {
        var result = DeploymentBuildInfo.Resolve(null, Env());

        Assert.Equal("unknown", result.CommitSha);
        Assert.Equal("none", result.CommitShaSource);
        Assert.Null(result.ImageDigest);
    }

    [Theory(DisplayName = "The image digest is reported only when it is a real sha256 digest")]
    [InlineData("sha256:" + "a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0a0", true)]
    [InlineData("latest", false)]
    [InlineData("sha256:short", false)]
    [InlineData("", false)]
    [Trait("Category", "Integration")]
    public void ImageDigest_IsValidated(string value, bool accepted)
    {
        var result = DeploymentBuildInfo.Resolve(null, Env(("HUDHUDNEST_IMAGE_DIGEST", value)));

        Assert.Equal(accepted ? value : null, result.ImageDigest);
    }

    [Fact(DisplayName = "A SHA-256 digest from the deploy script round-trips")]
    [Trait("Category", "Integration")]
    public void DigestRoundTrips()
    {
        var result = DeploymentBuildInfo.Resolve(null, Env(("HUDHUDNEST_BUILD_COMMIT", ImageSha), ("HUDHUDNEST_IMAGE_DIGEST", Digest)));

        Assert.Equal(Digest, result.ImageDigest);
    }
}
