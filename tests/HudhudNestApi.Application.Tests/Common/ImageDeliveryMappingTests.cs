using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Mappers;
using HudhudNestApi.Domain.Listings.Entities;

namespace HudhudNestApi.Application.Tests.Common;

/// <summary>Watermark design A': what a listing payload carries for its photos.</summary>
public sealed class ImageDeliveryMappingTests
{
    private sealed class FakeDelivery : IImageDeliveryService
    {
        public IReadOnlyList<int> Widths => new[] { 480, 800, 1280, 1920 };
        public bool IsManaged(string? storedUrl) => storedUrl?.Contains("/authenticated/") == true;
        public string? GetUrl(string? storedUrl, string? publicId, int width)
            => !IsManaged(storedUrl) ? storedUrl : publicId == "broken" ? null : $"https://cdn/signed/{publicId}/w{width}";
        public string? GetSrcSet(string? storedUrl, string? publicId)
            => !IsManaged(storedUrl) || publicId == "broken" ? null : $"https://cdn/signed/{publicId}/w480 480w";
        public string? GetPublishingUrl(string? storedUrl) => null;
    }

    [Fact]
    public void The_pass_through_service_returns_stored_URLs_unchanged_and_signs_nothing()
    {
        var service = new HudhudNestApi.Application.Common.Images.PassThroughImageDeliveryService();
        Assert.Equal(new[] { 480, 800, 1280, 1920 }, service.Widths);
        Assert.False(service.IsManaged("https://res.cloudinary.com/c/image/authenticated/v1/a.jpg"));
        Assert.Equal("https://x/a.jpg", service.GetUrl("https://x/a.jpg", "a", 800));
        Assert.Null(service.GetUrl(null, null, 800));
        Assert.Null(service.GetSrcSet("https://x/a.jpg", "a"));
        Assert.Null(service.GetPublishingUrl("https://x/a.jpg"));
    }

    private static Property PropertyWith(params PropertyImage[] images)
    {
        var p = Property.Create("شقة للبيع", "وصف كافٍ للإعلان", Guid.NewGuid(), HudhudNestApi.Domain.Enums.ListingType.ForSale);
        foreach (var i in images) p.Images.Add(i);
        return p;
    }

    private static PropertyImage Image(string pid, bool main, int order, bool managed = true)
        => new() { PublicId = pid, IsMain = main, SortOrder = order, Url = managed ? $"https://res/x/image/authenticated/v1/{pid}.jpg" : $"https://res/x/image/upload/v1/{pid}.jpg" };

    [Fact]
    public void Main_photo_is_card_size_and_every_photo_is_page_size_never_the_stored_reference()
    {
        var dto = PropertyMapper.ToDto(PropertyWith(Image("a", true, 0), Image("b", false, 1)), images: new FakeDelivery());
        Assert.Equal("https://cdn/signed/a/w800", dto.MainImageUrl);
        Assert.Equal(new[] { "https://cdn/signed/a/w1280", "https://cdn/signed/b/w1280" }, dto.ImageUrls);
        Assert.DoesNotContain(dto.ImageUrls, u => u.Contains("/authenticated/"));
    }

    [Fact]
    public void Lists_carry_the_main_srcset_only_and_detail_views_carry_one_per_photo()
    {
        var p = PropertyWith(Image("a", true, 0), Image("b", false, 1));
        var list = PropertyMapper.ToDto(p, images: new FakeDelivery());
        Assert.NotNull(list.MainImageSrcSet);
        Assert.Empty(list.ImageSrcSets);

        var detail = PropertyMapper.ToDto(p, includeVideo: true, images: new FakeDelivery());
        Assert.Equal(2, detail.ImageSrcSets.Count);
    }

    [Fact]
    public void A_photo_that_cannot_be_signed_is_dropped_and_the_original_is_never_a_fallback()
    {
        var dto = PropertyMapper.ToDto(PropertyWith(Image("broken", true, 0), Image("b", false, 1)), includeVideo: true, images: new FakeDelivery());
        Assert.Null(dto.MainImageUrl);
        Assert.Equal(new[] { "https://cdn/signed/b/w1280" }, dto.ImageUrls);
        Assert.Single(dto.ImageSrcSets); // stays parallel to ImageUrls
    }

    [Fact]
    public void A_legacy_photo_is_shown_as_stored_and_has_no_srcset()
    {
        var dto = PropertyMapper.ToDto(PropertyWith(Image("old", true, 0, managed: false)), includeVideo: true, images: new FakeDelivery());
        Assert.Equal("https://res/x/image/upload/v1/old.jpg", dto.MainImageUrl);
        Assert.Null(dto.MainImageSrcSet);
        Assert.Equal(new string?[] { null }, dto.ImageSrcSets);
    }

    [Fact]
    public void Without_a_delivery_service_the_stored_urls_pass_through_unchanged()
    {
        var dto = PropertyMapper.ToDto(PropertyWith(Image("a", true, 0, managed: false)));
        Assert.Equal("https://res/x/image/upload/v1/a.jpg", dto.MainImageUrl);
    }
}
