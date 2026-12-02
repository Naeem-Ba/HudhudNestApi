using HudhudNestApi.Domain.Listings.Enums;

namespace HudhudNestApi.Domain.Listings.Entities;

/// <summary>
/// The one video of a listing (at most one <see cref="PropertyVideoStatus.Ready"/> row per property, enforced by a
/// unique filtered index). The file lives in the media store, never in PostgreSQL; this row holds its reference and
/// the facts the server read from the stored file (not what the browser claimed). A replacement is first a
/// Pending row beside the Ready one and takes its place only after it has been verified.
/// </summary>
public class PropertyVideo
{
    // Deliberately not a BaseEntity: rows here are really deleted. The soft-delete conversion in AppDbContext would
    // leave a "deleted" Ready row behind that still occupies the one-Ready-per-property unique index and still
    // points at a file that no longer exists.
    public Guid Id { get; private set; } = Guid.NewGuid();
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public Guid PropertyId { get; set; }
    public Property Property { get; set; } = null!;

    /// <summary>Storage reference (Cloudinary public_id) for deletion and verification.</summary>
    public string PublicId { get; set; } = string.Empty;

    public string? Url { get; set; }

    /// <summary>A still frame, so the listing can show a thumbnail without loading the video.</summary>
    public string? PosterUrl { get; set; }

    public PropertyVideoStatus Status { get; set; } = PropertyVideoStatus.Pending;

    public double? DurationSeconds { get; set; }
    public long? SizeBytes { get; set; }
    public string? Format { get; set; }
    public string? VideoCodec { get; set; }
    public string? AudioCodec { get; set; }
    public DateTime? ReadyAt { get; set; }

    public static PropertyVideo CreatePending(Guid propertyId, string publicId) => new()
    {
        PropertyId = propertyId,
        PublicId = publicId,
        Status = PropertyVideoStatus.Pending
    };

    public void MarkReady(
        string url, string? posterUrl, double durationSeconds, long sizeBytes,
        string format, string videoCodec, string? audioCodec, DateTime utcNow)
    {
        Url = url;
        PosterUrl = posterUrl;
        DurationSeconds = durationSeconds;
        SizeBytes = sizeBytes;
        Format = format;
        VideoCodec = videoCodec;
        AudioCodec = audioCodec;
        Status = PropertyVideoStatus.Ready;
        ReadyAt = utcNow;
        UpdatedAt = utcNow;
    }
}
