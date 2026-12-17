using HudhudNestApi.Application.Common.Interfaces;

namespace HudhudNestApi.Application.Common.Images;

/// <summary>
/// Used where media lives in memory (Staging smoke tests), where Cloudinary is not configured and in unit tests:
/// every stored URL is returned as it is and nothing is signed.
/// </summary>
public sealed class PassThroughImageDeliveryService : IImageDeliveryService
{
    public IReadOnlyList<int> Widths => ImageDeliveryDefaults.Widths;
    public bool IsManaged(string? storedUrl) => false;
    public string? GetUrl(string? storedUrl, string? publicId, int width) => storedUrl;
    public string? GetSrcSet(string? storedUrl, string? publicId) => null;
    public string? GetPublishingUrl(string? storedUrl) => null;
}
