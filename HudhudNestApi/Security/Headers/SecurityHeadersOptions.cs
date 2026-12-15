namespace HudhudNestApi.Security.Headers;

public sealed class SecurityHeadersOptions
{
    public const string SectionName = "SecurityHeaders";

    public bool Enabled { get; set; } = true;

    /// <summary>Value of the X-Robots-Tag header on every API response. Empty turns the header off.</summary>
    public string RobotsTag { get; set; } = "noindex";

    public string ContentSecurityPolicy { get; set; }
        = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
}
