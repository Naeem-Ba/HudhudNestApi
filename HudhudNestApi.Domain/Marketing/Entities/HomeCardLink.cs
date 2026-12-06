namespace HudhudNestApi.Domain.Marketing.Entities;

/// <summary>
/// The only way an address gets onto a home card. An internal address is a path of this site; an external one must be
/// https on a host the platform allows (a short list in configuration). Anything else is refused, so a typo, a pasted
/// redirect or a hostile address can never send visitors elsewhere.
/// </summary>
public static class HomeCardLink
{
    /// <summary>Internal addresses that are never a card destination.</summary>
    private static readonly string[] BlockedPrefixes = ["/api", "/admin", "/auth", "/assets"];

    /// <summary>True when the address is acceptable; <paramref name="normalized"/> is what is stored and <paramref name="external"/> says which kind it is.</summary>
    public static bool TryNormalize(string? raw, IReadOnlyCollection<string> allowedExternalHosts, out string normalized, out bool external)
    {
        normalized = string.Empty;
        external = false;

        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var value = raw.Trim();
        if (value.Length > HomeCard.LinkMaxLength || value.Any(char.IsControl) || value.Contains('\\') || value.Contains(' '))
            return false;

        if (value.StartsWith('/'))
        {
            // "//host" is a scheme-relative external address; "/\" and encoded variants are refused above.
            if (value.StartsWith("//", StringComparison.Ordinal) || !IsInternalPath(value))
                return false;

            var path = value.Split('?', '#')[0];
            if (path.Contains("/../", StringComparison.Ordinal) || path.EndsWith("/..", StringComparison.Ordinal)
                || BlockedPrefixes.Any(p => path.Equals(p, StringComparison.OrdinalIgnoreCase) || path.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase)))
                return false;

            normalized = value;
            return true;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
            return false;
        if (uri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort)
            return false;

        var host = uri.IdnHost.ToLowerInvariant();
        if (!allowedExternalHosts.Any(h => host == h.ToLowerInvariant() || host.EndsWith("." + h.ToLowerInvariant(), StringComparison.Ordinal)))
            return false;

        normalized = uri.AbsoluteUri;
        external = true;
        return normalized.Length <= HomeCard.LinkMaxLength;
    }

    /// <summary>Whether a stored address is an external one (starts with https), for the client's "open in a new tab" decision.</summary>
    public static bool IsExternal(string url) => url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    // Written by hand rather than as a source-generated regex: the generator emits its helper types in a System namespace,
    // which the domain-namespace architecture rule (rightly) refuses inside this assembly.
    private const string InternalPathPunctuation = "-._~%/?=&#+@:,;";

    private static bool IsInternalPath(string value)
        => value.Length > 0 && value[0] == '/' && value.All(c => char.IsAsciiLetterOrDigit(c) || InternalPathPunctuation.Contains(c));
}
