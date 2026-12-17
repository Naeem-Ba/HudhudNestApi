using HudhudNestApi.Application.Common.Interfaces;

namespace HudhudNestApi.Infrastructure.Media;

/// <summary>
/// Closed-deal photos (Sold/Rented) are no longer shrunk by re-uploading them over themselves. The earlier
/// implementation re-uploaded the stored image under the same public id with the overwrite option set at quality 40 and
/// 1000 px, which destroyed the original (watermark design A', decision of 2026-12-17: the original is never replaced,
/// never lowered in quality or size, and never fetched through a public URL, which an authenticated original does not
/// have anyway).
///
/// Nothing is stored here any more. The photos of a closed deal are delivered through the same approved, watermarked
/// derivatives as every other photo (the smallest size is only a few tens of kilobytes), and any storage saving
/// belongs to a derived copy, never to the original. The sweep still calls this so its bookkeeping
/// (<c>ImagesCompactedAt</c>) keeps working; it is a successful no-op by design.
/// </summary>
public sealed class CloudinaryListingImageCompactor : IListingImageCompactor
{
    public Task<ImageCompactionResult> CompactAsync(
        string publicId, string currentUrl, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(publicId) || string.IsNullOrWhiteSpace(currentUrl))
            return Task.FromResult(ImageCompactionResult.Failure("PublicId and URL are required."));

        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ImageCompactionResult.Success());
    }
}

/// <summary>
/// Used where media lives in memory (Staging smoke tests): there is nothing to shrink, but the
/// sweep must still be able to complete so its bookkeeping can be exercised end to end.
/// </summary>
public sealed class NoOpListingImageCompactor : IListingImageCompactor
{
    public Task<ImageCompactionResult> CompactAsync(
        string publicId, string currentUrl, CancellationToken cancellationToken = default)
        => Task.FromResult(ImageCompactionResult.Success());
}
