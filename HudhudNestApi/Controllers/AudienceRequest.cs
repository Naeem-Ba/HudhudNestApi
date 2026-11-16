using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using HudhudNestApi.Application.Agencies.Analytics;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Controllers;

/// <summary>
/// What the audience counters (listing views, office events) read from a request: the visitor header,
/// a coarse fingerprint fallback, the honest-bot filter and the test-traffic secret. Shared so both counters
/// apply exactly the same rules.
/// </summary>
internal static partial class AudienceRequest
{
    public const string VisitorHeader = "X-Visitor-Id";
    public const string TestTrafficHeader = "X-HN-Test-Traffic";

    public static AudienceContext From(HttpContext http, IConfiguration configuration)
    {
        var userAgent = http.Request.Headers.UserAgent.ToString();
        var visitor = http.Request.Headers[VisitorHeader].ToString();
        return new AudienceContext(
            Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null,
            http.User.IsInRole(RoleNames.Admin),
            string.IsNullOrWhiteSpace(visitor) ? null : visitor.Trim(),
            Fingerprint(http, userAgent),
            IsAutomatedClient(userAgent),
            IsTestTraffic(http, configuration));
    }

    /// <summary>Coarse server-side fallback identity (network + user agent) for clients that sent no visitor id.</summary>
    public static string Fingerprint(HttpContext http, string userAgent)
    {
        var ip = http.Connection.RemoteIpAddress;
        var network = ip is null
            ? "unknown"
            : ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                ? string.Join('.', ip.ToString().Split('.').Take(3))   // /24
                : ip.ToString().Split(':').Take(4).Aggregate(string.Empty, (a, b) => a + b + ":"); // /64
        return $"{network}|{userAgent}";
    }

    /// <summary>
    /// Known crawlers, headless browsers, HTTP libraries and uptime probes. This is a courtesy filter
    /// against honest bots, not a defence: anyone can fake a browser user agent, which is what the
    /// per-viewer cooldown and the rate limit are for. An empty user agent counts as automated -
    /// every real browser and our Capacitor shells send one.
    /// </summary>
    public static bool IsAutomatedClient(string? userAgent)
        => string.IsNullOrWhiteSpace(userAgent) || AutomatedClientPattern().IsMatch(userAgent);

    [GeneratedRegex(
        @"bot\b|crawl|spider|slurp|headless|lighthouse|pagespeed|facebookexternalhit|whatsapp|telegram|preview|monitor|uptime|curl/|wget/|python-requests|python-urllib|aiohttp|httpclient|okhttp/\d.*\(compatible|go-http-client|java/|libwww|postman|insomnia|playwright|puppeteer|selenium|cypress",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AutomatedClientPattern();

    /// <summary>
    /// E2E and smoke traffic announces itself with the shared secret in <c>ListingViews:TestTrafficSecret</c>.
    /// With no secret configured the header is ignored, so nobody can switch counting off by guessing a header name.
    /// </summary>
    public static bool IsTestTraffic(HttpContext http, IConfiguration configuration)
    {
        var secret = configuration["ListingViews:TestTrafficSecret"];
        if (string.IsNullOrEmpty(secret))
            return false;

        var supplied = http.Request.Headers[TestTrafficHeader].ToString();
        if (string.IsNullOrEmpty(supplied))
            return false;

        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(supplied)),
            SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
    }
}
