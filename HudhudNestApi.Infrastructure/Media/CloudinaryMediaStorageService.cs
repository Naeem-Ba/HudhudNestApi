using CloudinaryDotNet;
using CloudinaryDotNet.Actions;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Models;

namespace HudhudNestApi.Infrastructure.Media;

public sealed class CloudinaryMediaStorageService : IMediaStorageService
{
    private readonly HttpClient _httpClient;
    private readonly Cloudinary _cloudinary;
    private readonly string? _folderPrefix;
    private readonly string _cloudName;

    public CloudinaryMediaStorageService(
        IOptions<CloudinaryOptions> options,
        HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(httpClient);

        _httpClient = httpClient;

        var value = options.Value;

        if (string.IsNullOrWhiteSpace(value.CloudName) ||
            string.IsNullOrWhiteSpace(value.ApiKey) ||
            string.IsNullOrWhiteSpace(value.ApiSecret))
        {
            throw new InvalidOperationException(
                "Cloudinary configuration is missing. Configure either " +
                "CLOUDINARY_URL or Cloudinary__CloudName, " +
                "Cloudinary__ApiKey and Cloudinary__ApiSecret.");
        }

        var account = new Account(
            value.CloudName,
            value.ApiKey,
            value.ApiSecret);

        _cloudinary = new Cloudinary(account);
        _cloudName = value.CloudName;
        _folderPrefix = string.IsNullOrWhiteSpace(value.FolderPrefix) ? null : value.FolderPrefix;
    }

    public Task<MediaUploadResult> UploadImageAsync(
        Stream content,
        string fileName,
        string contentType,
        string folder,
        CancellationToken cancellationToken = default)
        => UploadAsync(content, fileName, folder, deliveryType: null, cancellationToken);

    /// <summary>
    /// Stores the file with Cloudinary's <c>private</c> delivery type (platform audit 2026-11-18, HN-04):
    /// the stored URL does not open on its own, only a signed, expiring download URL does.
    /// </summary>
    public Task<MediaUploadResult> UploadPrivateImageAsync(
        Stream content,
        string fileName,
        string contentType,
        string folder,
        CancellationToken cancellationToken = default)
        => UploadAsync(content, fileName, folder, PrivateDeliveryType, cancellationToken);

    public async Task DeletePrivateImageAsync(
        string publicId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(publicId))
            throw new ArgumentException("PublicId is required.", nameof(publicId));

        cancellationToken.ThrowIfCancellationRequested();

        var result = await _cloudinary.DestroyAsync(new DeletionParams(publicId) { Type = PrivateDeliveryType });

        if (result.Error is not null)
            throw new InvalidOperationException(result.Error.Message);
    }

    public string? CreatePrivateDownloadUrl(string storedUrl, string? publicId, TimeSpan lifetime)
    {
        if (string.IsNullOrWhiteSpace(publicId) || !IsPrivateDeliveryUrl(storedUrl))
            return null;

        var expiresAt = DateTimeOffset.UtcNow.Add(lifetime).ToUnixTimeSeconds();
        return _cloudinary.DownloadPrivate(publicId, attachment: false, type: PrivateDeliveryType, expiresAt: expiresAt);
    }

    internal const string PrivateDeliveryType = "private";

    /// <summary>A Cloudinary delivery URL of a private asset: <c>.../image/private/...</c>.</summary>
    internal static bool IsPrivateDeliveryUrl(string? url)
        => !string.IsNullOrWhiteSpace(url)
           && url.Contains("/" + PrivateDeliveryType + "/", StringComparison.Ordinal);

    private async Task<MediaUploadResult> UploadAsync(
        Stream content,
        string fileName,
        string folder,
        string? deliveryType,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        if (content.CanSeek && content.Length == 0)
        {
            throw new InvalidOperationException(
                "Cannot upload an empty file.");
        }

        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException(
                "File name is required.",
                nameof(fileName));
        }

        if (string.IsNullOrWhiteSpace(folder))
        {
            throw new ArgumentException(
                "Folder is required.",
                nameof(folder));
        }

        var uploadParams = new ImageUploadParams
        {
            File = new FileDescription(fileName, content),
            Folder = _folderPrefix is null ? folder : $"{_folderPrefix}/{folder}",
            UseFilename = false,
            UniqueFilename = true,
            Overwrite = false,
            Transformation = StripMetadataTransformation()
        };

        if (deliveryType is not null)
            uploadParams.Type = deliveryType;

        ImageUploadResult result;
        try
        {
            result = await _cloudinary.UploadAsync(
                uploadParams,
                cancellationToken);
        }
        catch (Exception ex) when (IsProviderUnreachable(ex, cancellationToken))
        {
            // The provider is down or timed out. This escaped as an unhandled 500 with the exception text
            // (QA Phase 8, P8-D06); report it as a failed upload instead, like a provider-side error.
            return MediaUploadResult.Failed(ProviderUnavailableMessage);
        }

        if (result.Error is not null)
        {
            return MediaUploadResult.Failed(result.Error.Message);
        }

        if (result.SecureUrl is null ||
            string.IsNullOrWhiteSpace(result.PublicId))
        {
            return MediaUploadResult.Failed(
                "Cloudinary upload did not return a valid URL or PublicId.");
        }

        return MediaUploadResult.Success(
            result.SecureUrl.AbsoluteUri,
            result.PublicId);
    }

    /// <summary>
    /// Incoming transformation applied while the file is stored: <c>fl_force_strip</c> clears EXIF, IPTC and XMP,
    /// so the GPS position and device details of a phone photo never reach the public listing URL (QA phase 17,
    /// P17-D02). The pixels are not resized or recompressed by this flag.
    /// </summary>
    internal static Transformation StripMetadataTransformation() => new Transformation().Flags("force_strip");

    /// <summary>Shown to the user when the image provider cannot be reached.</summary>
    public const string ProviderUnavailableMessage =
        "خدمة تخزين الصور غير متاحة حالياً. حاول مرة أخرى بعد قليل.";

    /// <summary>
    /// A network failure or a timeout of the provider call, as opposed to the caller cancelling the request.
    /// </summary>
    internal static bool IsProviderUnreachable(Exception ex, CancellationToken callerToken)
        => ex is HttpRequestException or IOException or TimeoutException
           || (ex is OperationCanceledException && !callerToken.IsCancellationRequested);

    public async Task DeleteImageAsync(
        string publicId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(publicId))
        {
            throw new ArgumentException(
                "PublicId is required.",
                nameof(publicId));
        }

        cancellationToken.ThrowIfCancellationRequested();

        var result = await _cloudinary.DestroyAsync(
            new DeletionParams(publicId));

        cancellationToken.ThrowIfCancellationRequested();

        if (result.Error is not null)
        {
            throw new InvalidOperationException(result.Error.Message);
        }
    }

    // -- Video (listing videos, 2026-12-02) ---------------------------------------------------------

    /// <summary>
    /// Signs one direct browser upload: video type, mp4 only, a public id the server chose, valid for a short time.
    /// Signed parameters are exactly the ones the browser must send back; changing any of them breaks the signature.
    /// </summary>
    public VideoUploadTicket CreateVideoUploadTicket(string folder, string assetName, TimeSpan lifetime)
    {
        if (string.IsNullOrWhiteSpace(folder)) throw new ArgumentException("Folder is required.", nameof(folder));
        if (string.IsNullOrWhiteSpace(assetName)) throw new ArgumentException("Asset name is required.", nameof(assetName));

        var fullFolder = _folderPrefix is null ? folder : $"{_folderPrefix}/{folder}";
        var publicId = $"{fullFolder}/{assetName}";
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        var signed = new SortedDictionary<string, object>
        {
            ["allowed_formats"] = VideoAllowedFormats,
            ["public_id"] = publicId,
            ["timestamp"] = timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        var signature = _cloudinary.Api.SignParameters(signed);

        // lifetime is enforced by the store: it refuses a signature whose timestamp is more than an hour old.
        _ = lifetime;

        return new VideoUploadTicket(
            $"https://api.cloudinary.com/v1_1/{_cloudName}/video/upload",
            _cloudinary.Api.Account.ApiKey,
            timestamp,
            signature,
            publicId,
            VideoAllowedFormats);
    }

    internal const string VideoAllowedFormats = "mp4";

    public async Task<VideoAssetInfo?> GetVideoAssetAsync(string publicId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(publicId)) throw new ArgumentException("PublicId is required.", nameof(publicId));
        cancellationToken.ThrowIfCancellationRequested();

        var result = await _cloudinary.GetResourceAsync(
            new GetResourceParams(publicId) { ResourceType = ResourceType.Video }, cancellationToken);

        if (result.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        if (result.Error is not null)
            throw new InvalidOperationException(result.Error.Message);

        return CloudinaryVideoJson.Parse(publicId, result.JsonObj);
    }

    public async Task DeleteVideoAsync(string publicId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(publicId)) throw new ArgumentException("PublicId is required.", nameof(publicId));
        cancellationToken.ThrowIfCancellationRequested();

        // Video resource type: destroying a video as an image finds nothing and leaves the file (and its bill) behind.
        var result = await _cloudinary.DestroyAsync(new DeletionParams(publicId) { ResourceType = ResourceType.Video });

        if (result.Error is not null)
            throw new InvalidOperationException(result.Error.Message);
    }

    public string? BuildVideoPosterUrl(string publicId)
        => string.IsNullOrWhiteSpace(publicId)
            ? null
            : _cloudinary.Api.UrlVideoUp
                .Secure(true)
                .Format("jpg")
                .Transform(new Transformation().StartOffset("0").Width(960).Crop("limit"))
                .BuildUrl(publicId);

    public async Task<MediaFileResult?> GetImageAsync(
        string imageUrl,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(imageUrl))
        {
            throw new ArgumentException(
                "Image URL is required.",
                nameof(imageUrl));
        }

        if (!Uri.TryCreate(
                imageUrl,
                UriKind.Absolute,
                out var parsedImageUri))
        {
            throw new ArgumentException(
                "Image URL must be a valid absolute URL.",
                nameof(imageUrl));
        }

        using var response = await _httpClient.GetAsync(
            parsedImageUri,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var content = await response.Content.ReadAsByteArrayAsync(
            cancellationToken);

        var contentType = response.Content.Headers.ContentType?.MediaType
            ?? "application/octet-stream";

        var fileName = Path.GetFileName(parsedImageUri.AbsolutePath);

        if (string.IsNullOrWhiteSpace(fileName))
        {
            fileName = "image";
        }

        return new MediaFileResult(
            content,
            contentType,
            fileName);
    }
}