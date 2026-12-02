namespace HudhudNestApi.Application.Common.Models;

/// <summary>
/// What a browser needs to upload one video straight to the media store: a signed, short-lived authorisation the
/// server created for exactly one asset name and format. The browser never chooses the name, folder or type.
/// </summary>
public sealed record VideoUploadTicket(
    string UploadUrl,
    string ApiKey,
    long Timestamp,
    string Signature,
    string PublicId,
    string AllowedFormats);

/// <summary>
/// What the media store reports about a stored video, read by the server (never taken from the browser).
/// Null fields mean the store could not tell, and the verification then refuses the file.
/// </summary>
public sealed record VideoAssetInfo(
    string PublicId,
    string? SecureUrl,
    long? Bytes,
    double? DurationSeconds,
    string? Format,
    string? VideoCodec,
    string? AudioCodec,
    int? Width,
    int? Height);
