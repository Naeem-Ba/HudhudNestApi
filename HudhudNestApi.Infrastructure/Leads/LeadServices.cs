using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Leads;

namespace HudhudNestApi.Infrastructure.Leads;

/// <summary>
/// Keyed hash of the caller address. The key is derived from the existing phone-lookup HMAC secret with its own label, so
/// no new secret has to be deployed and the same hash cannot be used to look up phone numbers.
/// </summary>
public sealed class LeadClientKey : ILeadClientKey
{
    private readonly byte[] _key;

    public LeadClientKey(IConfiguration configuration)
    {
        var secret = configuration["Leads:ClientKeyHmacKey"]
                     ?? configuration["Security:PhoneLookupHmacKey"]
                     ?? configuration["Jwt:Key"]
                     ?? "hudhudnest-lead-client-key-dev-only";
        _key = SHA256.HashData(Encoding.UTF8.GetBytes("lead-client-key|" + secret));
    }

    public string Hash(string? ipAddress)
        => Convert.ToHexString(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(ipAddress ?? "unknown"))).ToLowerInvariant();
}

/// <summary>
/// Cloudflare Turnstile verification. Not configured (no secret) = no challenge is ever demanded and the hard limits alone
/// protect the endpoint. A verification outage fails closed for the challenged request only (the visitor retries).
/// </summary>
public sealed class TurnstileLeadChallengeVerifier : ILeadChallengeVerifier
{
    /// <summary>The widget of this form sets this action; a token solved for any other purpose is refused.</summary>
    public const string ExpectedAction = "public-lead";

    private const string VerifyUrl = "https://challenges.cloudflare.com/turnstile/v0/siteverify";

    private readonly HttpClient _http;
    private readonly IOptions<LeadOptions> _options;
    private readonly ILogger<TurnstileLeadChallengeVerifier> _logger;

    public TurnstileLeadChallengeVerifier(HttpClient http, IOptions<LeadOptions> options, ILogger<TurnstileLeadChallengeVerifier> logger)
    {
        _http = http;
        _options = options;
        _logger = logger;
    }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_options.Value.TurnstileSecretKey) && !string.IsNullOrWhiteSpace(_options.Value.TurnstileSiteKey);

    public string? SiteKey => _options.Value.TurnstileSiteKey;

    public async Task<bool> VerifyAsync(string? token, string? ipAddress, CancellationToken ct = default)
    {
        if (!IsConfigured) return true;
        if (string.IsNullOrWhiteSpace(token) || token.Length > 2048) return false;

        try
        {
            var form = new Dictionary<string, string>
            {
                ["secret"] = _options.Value.TurnstileSecretKey!,
                ["response"] = token,
            };
            if (!string.IsNullOrWhiteSpace(ipAddress)) form["remoteip"] = ipAddress;

            using var response = await _http.PostAsync(VerifyUrl, new FormUrlEncodedContent(form), ct);
            if (!response.IsSuccessStatusCode) return false;
            var body = await response.Content.ReadFromJsonAsync<TurnstileResponse>(cancellationToken: ct);
            if (body?.Success != true) return false; // includes a token that was already used (Cloudflare refuses it twice)

            // Solved for this form, on one of our own hosts.
            if (!string.Equals(body.Action, ExpectedAction, StringComparison.Ordinal))
            {
                _logger.LogWarning("Turnstile token refused: it was solved for another action.");
                return false;
            }
            var hosts = _options.Value.TurnstileAllowedHostnames;
            if (hosts.Count > 0 && !hosts.Contains(body.Hostname ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            {
                _logger.LogWarning("Turnstile token refused: it was solved on a host that is not allowed.");
                return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            _logger.LogWarning(ex, "Turnstile verification could not complete.");
            return false;
        }
    }

    private sealed record TurnstileResponse(
        [property: JsonPropertyName("success")] bool Success,
        [property: JsonPropertyName("hostname")] string? Hostname = null,
        [property: JsonPropertyName("action")] string? Action = null);
}
