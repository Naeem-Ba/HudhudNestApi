using System.Text.RegularExpressions;

namespace HudhudNestApi.Configuration;

/// <summary>
/// Which commit and image the running process came from (audit 2026-12-17). Production runs on the VPS, where
/// Render's RENDER_GIT_COMMIT does not exist and nobody sets Deployment__CommitSha, so /api/operational/version
/// answered "unknown" and a deploy could not be tied to the commit that passed the Production Gate.
///
/// Sources, strongest first:
///  1. HUDHUDNEST_BUILD_COMMIT - baked into the image at build time from the same commit as the OCI label
///     org.opencontainers.image.revision. It cannot drift from the code in the image and no one edits it at deploy time.
///  2. RENDER_GIT_COMMIT - only when the process really runs on Render (RENDER=true), never on the VPS. Render sets it
///     for every build, so it is what is really running; a hand-set value on a Render service goes stale (the Staging
///     gate then saw a September commit) and must never outrank it.
///  3. Deployment:CommitSha - a hand-set value kept for local/CI/docker-compose runs.
/// An image or Render value that is not a 40-character hex SHA is ignored; a configured value is ignored when it is
/// blank or the "REPLACE_WITH..." placeholder from .env.example (CI compose files set labels such as "local-smoke",
/// which stay accepted). The answer is never a made-up version: when nothing valid exists the SHA is "unknown" and
/// the source is "none".
/// </summary>
public static partial class DeploymentBuildInfo
{
    public const string Unknown = "unknown";

    [GeneratedRegex("^[0-9a-f]{40}$")]
    private static partial Regex CommitShaPattern();

    [GeneratedRegex("^sha256:[0-9a-f]{64}$")]
    private static partial Regex ImageDigestPattern();

    public sealed record Result(string CommitSha, string CommitShaSource, string? ImageDigest, bool ConfigDisagreesWithImage);

    public static Result Resolve(IConfiguration configuration) =>
        Resolve(configuration["Deployment:CommitSha"], Environment.GetEnvironmentVariable);

    public static Result Resolve(string? configuredCommitSha, Func<string, string?> environment)
    {
        var baked = Normalize(environment("HUDHUDNEST_BUILD_COMMIT"));
        var configured = NormalizeConfigured(configuredCommitSha);
        var onRender = string.Equals(environment("RENDER"), "true", StringComparison.OrdinalIgnoreCase);
        var render = onRender ? Normalize(environment("RENDER_GIT_COMMIT")) : null;

        var (sha, source) = baked is not null ? (baked, "image")
            : render is not null ? (render, "render")
            : configured is not null ? (configured, "config")
            : (Unknown, "none");

        var digest = environment("HUDHUDNEST_IMAGE_DIGEST")?.Trim().ToLowerInvariant();
        digest = digest is not null && ImageDigestPattern().IsMatch(digest) ? digest : null;

        var disagrees = baked is not null && configured is not null && baked != configured;
        return new Result(sha, source, digest, disagrees);
    }

    private static string? NormalizeConfigured(string? value)
    {
        var candidate = value?.Trim();
        return string.IsNullOrEmpty(candidate) || candidate.StartsWith("REPLACE_WITH", StringComparison.OrdinalIgnoreCase)
            ? null
            : candidate.ToLowerInvariant();
    }

    private static string? Normalize(string? value)
    {
        var candidate = value?.Trim().ToLowerInvariant();
        return candidate is not null && CommitShaPattern().IsMatch(candidate) ? candidate : null;
    }
}
