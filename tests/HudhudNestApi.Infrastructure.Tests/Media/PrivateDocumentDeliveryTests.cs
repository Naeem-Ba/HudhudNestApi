using HudhudNestApi.Infrastructure.Media;

namespace HudhudNestApi.Infrastructure.Tests.Media;

/// <summary>Platform audit 2026-11-18, HN-04: which stored URLs count as private files.</summary>
public sealed class PrivateDocumentDeliveryTests
{
    [Theory]
    [InlineData("https://res.cloudinary.com/demo/image/private/s--abc--/v1/svc/doc.png", true)]
    [InlineData("https://res.cloudinary.com/demo/image/upload/v1/svc/doc.png", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Recognises_private_delivery_urls(string? url, bool expected)
        => Assert.Equal(expected, CloudinaryMediaStorageService.IsPrivateDeliveryUrl(url));
}
