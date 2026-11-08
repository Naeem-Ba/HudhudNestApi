using System.Text;
using System.Text.RegularExpressions;

namespace HudhudNestApi.Observability;

/// <summary>
/// Turns what an app says about one of its own errors into a short, log-safe line (QA phase 21, D07).
///
/// The report endpoint is anonymous, so everything in it is attacker-controlled and may also carry personal data by
/// accident (an exception message that quotes a typed e-mail, a URL with a token, a phone number). The rules are:
/// keep only what helps to find the bug, cut it short, and replace anything that looks personal or secret with a
/// fixed placeholder. The result is only ever written to a log line and a counter whose labels come from fixed sets.
/// </summary>
internal static partial class ClientErrorSanitizer
{
    internal const int MaxMessageLength = 200;
    internal const int MaxNameLength = 60;
    internal const int MaxRouteLength = 120;
    internal const int MaxStackFrames = 4;
    internal const int MaxStackFrameLength = 160;

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex EmailPattern();

    // Three base64url parts separated by dots: a JWT (access tokens, Google/Apple identity tokens).
    [GeneratedRegex(@"\beyJ[A-Za-z0-9_\-]{5,}\.[A-Za-z0-9_\-]{5,}\.[A-Za-z0-9_\-]*", RegexOptions.CultureInvariant)]
    private static partial Regex JwtPattern();

    // Long opaque strings (refresh tokens, API keys, hashes, ids without dashes).
    [GeneratedRegex(@"\b[A-Za-z0-9_\-]{32,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex OpaquePattern();

    // A phone number or any long number: seven or more digits, allowing the usual separators.
    [GeneratedRegex(@"\+?\d[\d\s().\-]{5,}\d", RegexOptions.CultureInvariant)]
    private static partial Regex LongNumberPattern();

    [GeneratedRegex(@"https?://[^\s)'""]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex UrlPattern();

    [GeneratedRegex(@"^[0-9A-Za-z.\-+]{1,32}$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();

    [GeneratedRegex(@"^(?:\d+|[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|[0-9a-fA-F]{24,}|[A-Za-z0-9_\-]{20,})$",
        RegexOptions.CultureInvariant)]
    private static partial Regex IdSegmentPattern();

    /// <summary>Control characters are dropped (no forged log lines), personal-looking text is replaced, the rest is cut.</summary>
    internal static string Clean(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        var text = value.Length > maxLength * 4 ? value[..(maxLength * 4)] : value;
        text = UrlPattern().Replace(text, match => StripUrl(match.Value));
        text = EmailPattern().Replace(text, "[email]");
        text = JwtPattern().Replace(text, "[token]");
        text = OpaquePattern().Replace(text, "[token]");
        text = LongNumberPattern().Replace(text, match => CountDigits(match.Value) >= 7 ? "[number]" : match.Value);

        var builder = new StringBuilder(Math.Min(text.Length, maxLength));
        foreach (var ch in text)
        {
            if (builder.Length >= maxLength) break;
            builder.Append(char.IsControl(ch) ? ' ' : ch);
        }

        return builder.ToString().Trim();
    }

    /// <summary>A page path without query, fragment or host, with ids replaced by ":id" so routes group together.</summary>
    internal static string NormalizeRoute(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        var path = value.Trim();
        // Only http(s) addresses are parsed as URLs: on Linux a bare "/a/b" is also a valid absolute (file) URI.
        if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            path = Uri.TryCreate(path, UriKind.Absolute, out var absolute) ? absolute.AbsolutePath : "/";
        }
        var cut = path.IndexOfAny(['?', '#']);
        if (cut >= 0) path = path[..cut];
        if (path.Length > MaxRouteLength * 2) path = path[..(MaxRouteLength * 2)];

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Take(8)
            .Select(segment => IdSegmentPattern().IsMatch(segment) ? ":id" : Clean(segment, 40));
        var normalized = "/" + string.Join('/', segments);
        return normalized.Length > MaxRouteLength ? normalized[..MaxRouteLength] : normalized;
    }

    /// <summary>"web", "android" or "ios"; anything else is "unknown".</summary>
    internal static string Platform(string? value)
    {
        var lowered = value?.Trim().ToLowerInvariant();
        return lowered is "web" or "android" or "ios" ? lowered : "unknown";
    }

    internal static string Version(string? value)
        => value is not null && VersionPattern().IsMatch(value.Trim()) ? value.Trim() : "unknown";

    internal static string Kind(string? value)
    {
        var lowered = value?.Trim().ToLowerInvariant();
        return lowered is "js" or "promise" or "render" or "chunk" or "http" or "native" ? lowered : "other";
    }

    /// <summary>The first frames only, each reduced to "function (file:line:col)" without host or query.</summary>
    internal static string Stack(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        var frames = value.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => Clean(line, MaxStackFrameLength))
            .Where(line => line.Length > 0)
            .Take(MaxStackFrames);
        return string.Join(" | ", frames);
    }

    private static string StripUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return "[url]";
        // Keep the file or route (useful in a stack frame), drop host, query and fragment.
        return uri.AbsolutePath;
    }

    private static int CountDigits(string text)
    {
        var count = 0;
        foreach (var ch in text)
            if (char.IsDigit(ch)) count++;
        return count;
    }
}
