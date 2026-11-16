using System.Text.RegularExpressions;

namespace HudhudNestApi.Domain.Agencies.Profile;

/// <summary>The social networks an office may link to (offices directory P4). Stored by name.</summary>
public enum AgencySocialNetwork
{
    Facebook = 1,
    Instagram = 2,
    WhatsApp = 3,
    Telegram = 4,
    X = 5,
    LinkedIn = 6,
    YouTube = 7,
    TikTok = 8
}

/// <summary>
/// Rules for an office's website and social links. Every link the page renders comes out of here, so a
/// stored value is always either an https URL on the network's own domain or, for WhatsApp, a phone
/// number in international form (the page builds the wa.me link). Nothing else can reach an href.
/// </summary>
public static class AgencyContactLinks
{
    public const int MaxLength = 300;

    private static readonly IReadOnlyDictionary<AgencySocialNetwork, string[]> Hosts = new Dictionary<AgencySocialNetwork, string[]>
    {
        [AgencySocialNetwork.Facebook] = ["facebook.com", "fb.com"],
        [AgencySocialNetwork.Instagram] = ["instagram.com"],
        [AgencySocialNetwork.Telegram] = ["t.me", "telegram.me"],
        [AgencySocialNetwork.X] = ["x.com", "twitter.com"],
        [AgencySocialNetwork.LinkedIn] = ["linkedin.com"],
        [AgencySocialNetwork.YouTube] = ["youtube.com", "youtu.be"],
        [AgencySocialNetwork.TikTok] = ["tiktok.com"],
    };

    /// <summary>Where a bare "@handle" is accepted, the URL it stands for.</summary>
    private static readonly IReadOnlyDictionary<AgencySocialNetwork, string> HandleBase = new Dictionary<AgencySocialNetwork, string>
    {
        [AgencySocialNetwork.Instagram] = "https://instagram.com/",
        [AgencySocialNetwork.Telegram] = "https://t.me/",
        [AgencySocialNetwork.X] = "https://x.com/",
        [AgencySocialNetwork.TikTok] = "https://www.tiktok.com/@",
    };

    /// <summary>
    /// The website as it will be stored: https only (a bare "example.com" gets https:// in front),
    /// with a real host and no credentials. Null for empty input; false for anything else.
    /// </summary>
    public static bool TryNormalizeWebsite(string? raw, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(raw)) return true;
        var value = raw.Trim();
        if (!value.Contains("://", StringComparison.Ordinal)) value = "https://" + value;
        if (!TryParseHttps(value, out var uri) || !uri.Host.Contains('.', StringComparison.Ordinal)) return false;
        normalized = uri.AbsoluteUri;
        return normalized.Length <= MaxLength;
    }

    /// <summary>The social link as it will be stored, or false when it is not a link to that network.</summary>
    public static bool TryNormalize(AgencySocialNetwork network, string? raw, out string? normalized)
    {
        normalized = null;
        if (string.IsNullOrWhiteSpace(raw)) return true;
        var value = raw.Trim();

        if (network == AgencySocialNetwork.WhatsApp)
            return TryNormalizePhone(value, out normalized);

        if (!Hosts.TryGetValue(network, out var hosts)) return false;

        if (value.StartsWith('@') && HandleBase.TryGetValue(network, out var handleBase))
        {
            var handle = value[1..];
            if (!Handle.IsMatch(handle)) return false;
            value = handleBase + handle;
        }
        else if (!value.Contains("://", StringComparison.Ordinal))
        {
            value = "https://" + value;
        }

        if (!TryParseHttps(value, out var uri)) return false;
        var host = uri.Host.ToLowerInvariant();
        if (!hosts.Any(h => host == h || host.EndsWith("." + h, StringComparison.Ordinal))) return false;
        // A profile, not the network's home page.
        if (uri.AbsolutePath.Trim('/').Length == 0) return false;

        normalized = uri.AbsoluteUri;
        return normalized.Length <= MaxLength;
    }

    /// <summary>
    /// WhatsApp number in international form: "+" then 8 to 15 digits. Spaces, dashes, dots and brackets
    /// are dropped; a leading 00 becomes +. A local number without a country code is refused, because
    /// wa.me cannot open it.
    /// </summary>
    public static bool TryNormalizePhone(string raw, out string? normalized)
    {
        normalized = null;
        var compact = Separators.Replace(raw.Trim(), string.Empty);
        if (compact.StartsWith("00", StringComparison.Ordinal)) compact = "+" + compact[2..];
        if (!Phone.IsMatch(compact)) return false;
        normalized = compact;
        return true;
    }

    private static bool TryParseHttps(string value, out Uri uri)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out uri!)) return false;
        return uri.Scheme == Uri.UriSchemeHttps
            && string.IsNullOrEmpty(uri.UserInfo)
            && uri.IsDefaultPort
            && uri.HostNameType == UriHostNameType.Dns;
    }

    // Plain compiled regexes: the source generator would emit types outside the Domain namespace, which the
    // architecture guard (DomainNamespaceGuardTests) refuses.
    private static readonly Regex Handle = new(@"^[A-Za-z0-9._]{1,64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Separators = new(@"[\s\-().]", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Phone = new(@"^\+[1-9][0-9]{7,14}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
}
