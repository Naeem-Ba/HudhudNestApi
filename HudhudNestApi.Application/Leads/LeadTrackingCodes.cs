using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using HudhudNestApi.Domain.Leads;

namespace HudhudNestApi.Application.Leads;

/// <summary>
/// The secret a visitor keeps to follow their own request without an account. A code is 16 characters (80 bits) from a 32-letter
/// alphabet without look-alikes, drawn from <see cref="RandomNumberGenerator"/>, shown once as XXXX-XXXX-XXXX-XXXX. Only an HMAC of it
/// is stored, keyed with a secret that is not in the database, so a leaked table cannot be turned back into working codes. The HMAC
/// also covers the reference number, so a code works for exactly one request. It is compared in constant time and is never logged,
/// put in a URL, or returned again.
/// </summary>
public sealed class LeadTrackingCodes
{
    public const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    public const int CodeLength = 16;

    /// <summary>How long the link in an e-mail keeps working. The grace period is 7 days; the rest is for a message read late.</summary>
    public const int LinkDays = 45;

    private const string LinkPrefix = "k";

    private readonly IOptions<LeadOptions> _options;
    private readonly TimeProvider _time;

    public LeadTrackingCodes(IOptions<LeadOptions> options, TimeProvider? time = null)
    {
        _options = options;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>False when no key is configured: nothing is issued and nothing can be verified.</summary>
    public bool Enabled => _options.Value.TrackingKeys.Count > 0
        && _options.Value.TrackingKeys.ContainsKey(_options.Value.ActiveTrackingKeyVersion);

    public sealed record Issued(string Code, string Hash, int KeyVersion);

    /// <summary>A new random code for <paramref name="referenceCode"/>; null when tracking is off.</summary>
    public Issued? Issue(string referenceCode)
    {
        if (!Enabled) return null;
        var version = _options.Value.ActiveTrackingKeyVersion;
        Span<char> chars = stackalloc char[CodeLength];
        for (var i = 0; i < CodeLength; i++)
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        var code = new string(chars);
        return new Issued(Format(code), Hash(version, referenceCode, code)!, version);
    }

    /// <summary>
    /// True when <paramref name="code"/> belongs to this request. A request without a stored hash, an unknown key version, a
    /// malformed code and a wrong code all give the same answer, and the HMAC is computed in every case.
    /// </summary>
    public bool Verify(string referenceCode, string? storedHash, int? keyVersion, string? code)
    {
        // An e-mailed link carries a signed, expiring token instead of the code: it answers for exactly one request.
        if (LooksLikeLinkToken(code)) return VerifyLink(referenceCode, code!);
        var normalized = Normalize(code);
        var probe = Hash(keyVersion ?? _options.Value.ActiveTrackingKeyVersion, referenceCode, normalized ?? new string('A', CodeLength));
        if (normalized is null || probe is null || string.IsNullOrEmpty(storedHash) || keyVersion is null) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(probe), Encoding.ASCII.GetBytes(storedHash));
    }

    /// <summary>
    /// A token for the link in an e-mail sent to the visitor's own address, so that confirming a request never depends on a code
    /// they may have lost. It is a signature over the reference number and an expiry date (nothing is stored), valid for
    /// <see cref="LinkDays"/> days, for one request only, and gives exactly what the code gives: the state and the customer's own
    /// answers, never a name, phone or office. It travels in the part of the address after '#', which browsers do not send to servers.
    /// Null when tracking is off.
    /// </summary>
    public string? IssueLink(string referenceCode)
    {
        if (!Enabled) return null;
        var version = _options.Value.ActiveTrackingKeyVersion;
        var expires = _time.GetUtcNow().AddDays(LinkDays).ToUnixTimeSeconds();
        var signature = LinkSignature(version, referenceCode, expires);
        return signature is null ? null : $"{LinkPrefix}{version}.{expires}.{signature}";
    }

    public static bool LooksLikeLinkToken(string? value)
        => value is { Length: > 6 and <= 64 } && value[0] == 'k' && value.Count(c => c == '.') == 2;

    private bool VerifyLink(string referenceCode, string token)
    {
        var parts = token[1..].Split('.');
        var versionOk = int.TryParse(parts[0], out var version);
        var expiresOk = long.TryParse(parts[1], out var expires);
        var parsed = versionOk && expiresOk;
        // The signature is computed in every case so a wrong token takes as long as a right one.
        var expected = LinkSignature(versionOk ? version : _options.Value.ActiveTrackingKeyVersion, referenceCode, expiresOk ? expires : 0);
        if (!parsed || expected is null || parts[2].Length != expected.Length) return false;
        var fresh = _time.GetUtcNow().ToUnixTimeSeconds() <= expires;
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(parts[2]), Encoding.ASCII.GetBytes(expected)) && fresh;
    }

    private string? LinkSignature(int version, string referenceCode, long expires)
    {
        if (!_options.Value.TrackingKeys.TryGetValue(version, out var key) || string.IsNullOrEmpty(key)) return null;
        var data = Encoding.UTF8.GetBytes($"lead-link:v1:{referenceCode.Trim().ToUpperInvariant()}:{expires}");
        return Base64Url(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), data));
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Upper-case letters and digits of the alphabet, separators removed; null when it cannot be a code.</summary>
    public static string? Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > 64) return null;
        var sb = new StringBuilder(CodeLength);
        foreach (var ch in input)
        {
            if (ch is '-' or ' ' or '_') continue;
            var up = char.ToUpperInvariant(ch);
            if (Alphabet.IndexOf(up) < 0) return null;
            sb.Append(up);
        }
        return sb.Length == CodeLength ? sb.ToString() : null;
    }

    public static string Format(string code) => $"{code[..4]}-{code[4..8]}-{code[8..12]}-{code[12..]}";

    private string? Hash(int version, string referenceCode, string normalizedCode)
    {
        if (!_options.Value.TrackingKeys.TryGetValue(version, out var key) || string.IsNullOrEmpty(key)) return null;
        var data = Encoding.UTF8.GetBytes($"lead-track:v1:{referenceCode.Trim().ToUpperInvariant()}:{normalizedCode}");
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), data));
    }
}
