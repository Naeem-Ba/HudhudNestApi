using HudhudNestApi.Application.Common.Models;

namespace HudhudNestApi.Application.Listings.Videos;

/// <summary>
/// The rules for a listing video (his decision 2026-12-02, not to be changed without him): one video, at most 180
/// seconds, at most 100 MB (100,000,000 bytes), MP4 with H.264 video and AAC audio (a silent video is accepted).
/// The check runs on what the media store read from the stored file, so a renamed or broken file is refused and a
/// request that skips the browser cannot skip the check. A file whose facts cannot be read is refused too.
/// </summary>
public static class PropertyVideoPolicy
{
    public const double MaxDurationSeconds = 180d;
    public const long MaxBytes = 100_000_000;
    public const string AllowedFormat = "mp4";
    public const string AllowedVideoCodec = "h264";
    public const string AllowedAudioCodec = "aac";

    /// <summary>How long a signed upload may take to start; a Pending row older than the sweep age is cleaned up.</summary>
    public static readonly TimeSpan UploadTicketLifetime = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan PendingMaxAge = TimeSpan.FromHours(2);
    public const int MaxUploadSessionsPerPropertyPerDay = 5;

    public const string NotFound = "VIDEO_NOT_UPLOADED";
    public const string Unreadable = "VIDEO_UNREADABLE";
    public const string TooLong = "VIDEO_TOO_LONG";
    public const string TooLarge = "VIDEO_TOO_LARGE";
    public const string BadFormat = "VIDEO_BAD_FORMAT";
    public const string BadCodec = "VIDEO_BAD_CODEC";
    public const string UploadLimit = "VIDEO_UPLOAD_LIMIT_REACHED";

    /// <summary>The first rule the file breaks (a code the app translates), or null when it is acceptable.</summary>
    public static string? Validate(VideoAssetInfo? info)
    {
        if (info is null)
            return NotFound;

        if (info.Bytes is not > 0 || info.DurationSeconds is not > 0 || string.IsNullOrWhiteSpace(info.Format)
            || string.IsNullOrWhiteSpace(info.VideoCodec))
            return Unreadable;

        if (info.Bytes > MaxBytes)
            return TooLarge;

        if (info.DurationSeconds > MaxDurationSeconds)
            return TooLong;

        if (!string.Equals(info.Format, AllowedFormat, StringComparison.OrdinalIgnoreCase))
            return BadFormat;

        if (!string.Equals(Normalise(info.VideoCodec), AllowedVideoCodec, StringComparison.Ordinal))
            return BadCodec;

        // No audio track is fine; an audio track must be AAC.
        var audio = Normalise(info.AudioCodec);
        if (audio.Length > 0 && audio != "none" && audio != AllowedAudioCodec)
            return BadCodec;

        return null;
    }

    private static string Normalise(string? codec)
        => (codec ?? string.Empty).Trim().ToLowerInvariant().Replace(".", "").Replace("-", "");
}
