namespace HudhudNestApi.Application.Common.Images;

/// <summary>Constants shared by the delivery service and its consumers (cards use 480/800, pages 1280/1920).</summary>
public static class ImageDeliveryDefaults
{
    public static readonly IReadOnlyList<int> Widths = new[] { 480, 800, 1280, 1920 };

    /// <summary>Width used where a single URL stands for a photo (details page and full-size lists).</summary>
    public const int DefaultWidth = 1280;

    /// <summary>Width used for list cards, search results and thumbnails.</summary>
    public const int CardWidth = 800;

    public const int ThumbnailWidth = 480;

    /// <summary>Width of the JPEG handed to social networks (Instagram accepts at most 1440).</summary>
    public const int PublishingWidth = 1280;

    /// <summary>Delivery-type segment Cloudinary puts in the URL of an authenticated asset.</summary>
    public const string AuthenticatedSegment = "/image/authenticated/";

    /// <summary>Largest accepted decoded size of an uploaded photo, in pixels (guards decompression bombs).</summary>
    public const long MaxPixels = 40_000_000;

    /// <summary>Longest accepted side of an uploaded photo, in pixels.</summary>
    public const int MaxSide = 12_000;

    /// <summary>Smallest accepted side: below this a watermark would cover the picture.</summary>
    public const int MinSide = 100;
}
