namespace HudhudNestApi.Application.Listings.Videos;

/// <summary>The video shown on a listing (Ready only). The detail page and the owner's edit form get it; search lists get only HasVideo.</summary>
public sealed record PropertyVideoDto(string Url, string? PosterUrl, double? DurationSeconds, long? SizeBytes);

/// <summary>Everything the browser needs to send one video straight to the media store, plus the limits it checks first.</summary>
public sealed record PropertyVideoUploadSessionDto(
    Guid SessionId,
    string UploadUrl,
    string ApiKey,
    long Timestamp,
    string Signature,
    string PublicId,
    string AllowedFormats,
    long MaxBytes,
    double MaxDurationSeconds);
