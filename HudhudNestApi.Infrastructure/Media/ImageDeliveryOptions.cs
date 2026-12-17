namespace HudhudNestApi.Infrastructure.Media;

/// <summary>
/// Settings of the watermarked listing-photo delivery (design A', 2026-12-17). Nothing here is a secret: signing uses
/// the Cloudinary account already configured for uploads.
/// </summary>
public sealed class ImageDeliveryOptions
{
    public const string SectionName = "ImageDelivery";

    /// <summary>
    /// Feature flag. Off (default): new listing photos are uploaded exactly as before (public type) and nothing changes.
    /// On: new listing photos are stored as authenticated originals and shown only as signed, watermarked derivatives.
    /// Photos that are already authenticated keep being delivered signed even when this is switched off, because
    /// they have no public URL to fall back to.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>The watermark version that delivery URLs use (named transformations wm_{Version}_w{width}). Changing it
    /// re-watermarks every photo without re-uploading. The named transformations must exist first (ops/watermark).</summary>
    public string WatermarkVersion { get; set; } = "v1";

    /// <summary>
    /// Whether to add <c>f_auto,q_auto</c> after the named transformation (WebP where the browser supports it).
    /// This has to be part of the signed URL: appended later it would be rejected by Strict Transformations.
    /// </summary>
    public bool AutoFormat { get; set; } = true;

    internal static bool IsValidVersion(string? version)
        => !string.IsNullOrWhiteSpace(version) && version.Length <= 16 && version.All(c => char.IsAsciiLetterOrDigit(c));
}
