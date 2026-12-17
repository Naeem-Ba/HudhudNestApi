namespace HudhudNestApi.Application.Common.Interfaces;

/// <summary>
/// The only way a listing photo (property or short-stay) reaches a client: a watermarked, size-limited,
/// provider-signed derivative. There is deliberately no member that returns, signs or builds a URL for the
/// original file (watermark design A', 2026-12-17): an original stored as an authenticated asset cannot be
/// opened by any URL this service produces.
/// </summary>
public interface IImageDeliveryService
{
    /// <summary>The approved delivery widths, ascending (480, 800, 1280, 1920). Nothing else is ever signed.</summary>
    IReadOnlyList<int> Widths { get; }

    /// <summary>
    /// True when <paramref name="storedUrl"/> belongs to an asset stored as authenticated, i.e. one that is
    /// only reachable through this service. False for legacy public uploads that were not migrated yet.
    /// </summary>
    bool IsManaged(string? storedUrl);

    /// <summary>
    /// The delivery URL for the smallest approved width that is at least <paramref name="width"/> (or the largest
    /// when the request is bigger than all of them). A managed asset yields a signed watermarked URL, or null when
    /// it cannot be signed (never the original). A legacy asset is returned as stored, unchanged, until it is migrated.
    /// </summary>
    string? GetUrl(string? storedUrl, string? publicId, int width);

    /// <summary>
    /// A <c>srcset</c> value ("url 480w, url 800w, ...") for a managed asset, or null for a legacy one
    /// (the client then builds its own legacy sizes) or when signing is unavailable.
    /// </summary>
    string? GetSrcSet(string? storedUrl, string? publicId);

    /// <summary>
    /// For leaving the platform (social networks): the signed watermarked URL at the largest sensible size, always a
    /// JPEG (Instagram accepts nothing else). Null for a legacy public photo or when signing is unavailable - callers
    /// must then use their legacy path and never a stored authenticated reference.
    /// </summary>
    string? GetPublishingUrl(string? storedUrl);
}
