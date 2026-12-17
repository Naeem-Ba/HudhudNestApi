using CloudinaryDotNet;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Common.Images;
using HudhudNestApi.Application.Common.Interfaces;

namespace HudhudNestApi.Infrastructure.Media;

/// <summary>
/// Builds the signed, watermarked delivery URLs of authenticated Cloudinary originals (design A'). Every URL is
/// <c>.../image/authenticated/s--SIGNATURE--/t_wm_{version}_w{width}[/f_auto,q_auto]/{publicId}.jpg</c>: the signature
/// covers the whole path, so changing the width, dropping the watermark or adding an effect invalidates it (401).
/// Signing happens only here, with Cloudinary's own algorithm; no member produces a URL of the original file.
/// </summary>
public sealed class CloudinaryImageDeliveryService : IImageDeliveryService
{
    private readonly Cloudinary _cloudinary;
    private readonly string _managedPrefix;
    private readonly IOptionsMonitor<ImageDeliveryOptions> _options;
    private readonly ILogger<CloudinaryImageDeliveryService>? _logger;

    public CloudinaryImageDeliveryService(
        IOptions<CloudinaryOptions> cloudinary,
        IOptionsMonitor<ImageDeliveryOptions> options,
        ILogger<CloudinaryImageDeliveryService>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(cloudinary);
        ArgumentNullException.ThrowIfNull(options);
        var c = cloudinary.Value;
        _cloudinary = new Cloudinary(new Account(c.CloudName, c.ApiKey, c.ApiSecret)) { Api = { Secure = true } };
        // Only an authenticated URL of THIS cloud is ours to sign; text that merely contains such a URL, or one of another cloud, is not.
        _managedPrefix = $"https://res.cloudinary.com/{c.CloudName}{ImageDeliveryDefaults.AuthenticatedSegment}";
        _options = options;
        _logger = logger;
    }

    public IReadOnlyList<int> Widths => ImageDeliveryDefaults.Widths;

    public bool IsManaged(string? storedUrl)
        => !string.IsNullOrWhiteSpace(storedUrl)
           && storedUrl.StartsWith(_managedPrefix, StringComparison.Ordinal)
           && !storedUrl.Any(char.IsWhiteSpace)
           && !IsDeliveryUrl(storedUrl);

    internal static bool IsAuthenticatedUrl([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? url)
        => !string.IsNullOrWhiteSpace(url)
           && url.Contains(ImageDeliveryDefaults.AuthenticatedSegment, StringComparison.Ordinal);

    /// <summary>An already finished watermarked delivery URL (it carries the approved named transformation).</summary>
    internal static bool IsDeliveryUrl(string? url)
        => !string.IsNullOrWhiteSpace(url) && url.Contains("/t_wm_", StringComparison.Ordinal);

    public string? GetUrl(string? storedUrl, string? publicId, int width)
    {
        if (string.IsNullOrWhiteSpace(storedUrl)) return null;
        if (!IsManaged(storedUrl)) return storedUrl; // a legacy public upload (shown as before until migrated) or an URL that is already a delivery URL

        return Sign(string.IsNullOrWhiteSpace(publicId) ? PublicIdFromUrl(storedUrl) : publicId, NearestWidth(width));
    }

    public string? GetSrcSet(string? storedUrl, string? publicId)
    {
        if (!IsManaged(storedUrl)) return null;

        if (string.IsNullOrWhiteSpace(publicId)) publicId = PublicIdFromUrl(storedUrl);

        var parts = new List<string>(Widths.Count);
        foreach (var w in Widths)
        {
            var url = Sign(publicId, w);
            if (url is null) return null; // all or nothing
            parts.Add($"{url} {w}w");
        }
        return string.Join(", ", parts);
    }

    public string? GetPublishingUrl(string? storedUrl)
    {
        if (!IsManaged(storedUrl)) return null;
        return Sign(PublicIdFromUrl(storedUrl), ImageDeliveryDefaults.PublishingWidth, jpegOnly: true);
    }

    /// <summary>
    /// The provider id inside a stored authenticated URL (<c>.../image/authenticated/[s--sig--/]v1234567890/folder/id.jpg</c>).
    /// Lets read paths that only project the URL column deliver the photo without also reading <c>PublicId</c>.
    /// Null when no version segment is found (the URL is then not signed at all, never guessed).
    /// </summary>
    internal static string? PublicIdFromUrl(string? url)
    {
        if (!IsAuthenticatedUrl(url)) return null;

        var path = url![(url.IndexOf(ImageDeliveryDefaults.AuthenticatedSegment, StringComparison.Ordinal)
                         + ImageDeliveryDefaults.AuthenticatedSegment.Length)..];
        var cut = path.IndexOfAny(new[] { '?', '#' });
        if (cut >= 0) path = path[..cut];

        var segments = path.Split('/');
        var version = Array.FindIndex(segments, x => x.Length >= 9 && x[0] == 'v' && x.Skip(1).All(char.IsAsciiDigit));
        if (version < 0 || version == segments.Length - 1) return null;

        var id = string.Join('/', segments[(version + 1)..]);
        var dot = id.LastIndexOf('.');
        if (dot > id.LastIndexOf('/')) id = id[..dot];
        return string.IsNullOrWhiteSpace(id) ? null : Uri.UnescapeDataString(id);
    }

    internal static int NearestWidth(int requested)
    {
        foreach (var w in ImageDeliveryDefaults.Widths)
            if (w >= requested) return w;
        return ImageDeliveryDefaults.Widths[^1];
    }

    private string? Sign(string? publicId, int width, bool jpegOnly = false)
    {
        if (string.IsNullOrWhiteSpace(publicId)) return null;

        var options = _options.CurrentValue;
        if (!ImageDeliveryOptions.IsValidVersion(options.WatermarkVersion))
        {
            _logger?.LogError("ImageDelivery:WatermarkVersion is not valid; no image URL is issued.");
            return null;
        }

        var transformation = new Transformation().Named($"wm_{options.WatermarkVersion}_w{width}");
        if (jpegOnly)
            transformation = transformation.Chain().FetchFormat("jpg").Quality("auto");
        else if (options.AutoFormat)
            transformation = transformation.Chain().FetchFormat("auto").Quality("auto");

        return _cloudinary.Api.UrlImgUp
            .Action("authenticated")
            .Secure(true)
            .Signed(true)
            .Format("jpg")
            .Transform(transformation)
            .BuildUrl(publicId);
    }
}
