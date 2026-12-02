using HudhudNestApi.Application.Listings.Mappers;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Domain.Listings.Entities;

namespace HudhudNestApi.Application.Tests.Listings;

/// <summary>
/// The three listing dates stay apart (2026-12-02): PublishedAt is the original publication and never moves,
/// RenewedAt moves only when the publication window is extended, UpdatedAt follows ordinary edits.
/// </summary>
public sealed class ListingDatesTests
{
    private static Property Draft() => Property.Create("شقة للبيع", "وصف كافٍ للإعلان", Guid.NewGuid(), ListingType.ForSale, isPublished: false);
    private static Property Live() => Property.Create("شقة للبيع", "وصف كافٍ للإعلان", Guid.NewGuid(), ListingType.ForSale);

    [Fact]
    public void FirstPublication_SetsPublishedAt_AndIsNotARenewal()
    {
        var property = Draft();
        Assert.Null(property.PublishedAt);

        property.Publish();

        Assert.NotNull(property.PublishedAt);
        Assert.Null(property.RenewedAt);
        Assert.Equal("published", property.DisplayDateKind);
        Assert.Equal(property.PublishedAt, property.DisplayDate);
    }

    [Fact]
    public void HideAndShowAgain_KeepsTheOriginalPublishedAt_AndDoesNotRenew()
    {
        var property = Live();
        var original = property.PublishedAt;
        Assert.NotNull(original);

        property.Unpublish();
        Thread.Sleep(20);
        property.Publish();

        Assert.Equal(original, property.PublishedAt);
        Assert.Null(property.RenewedAt);
    }

    [Fact]
    public void Edits_ChangeNeitherPublishedAtNorRenewedAt()
    {
        var property = Live();
        var published = property.PublishedAt;
        var before = property.UpdatedAt;
        Thread.Sleep(20);

        property.UpdateTitle("عنوان جديد");
        property.UpdateDescription("وصف جديد كافٍ");
        property.ChangeStatus(PropertyStatus.Reserved);

        Assert.Equal(published, property.PublishedAt);
        Assert.Null(property.RenewedAt);
        Assert.True(property.UpdatedAt > before);
    }

    [Fact]
    public void Extension_SetsRenewedAt_AndLeavesPublishedAtAlone()
    {
        var property = Live();
        property.ExpiresAt = DateTime.UtcNow.AddDays(5);
        var published = property.PublishedAt;
        var paidAt = DateTime.UtcNow.AddMinutes(3);

        property.ExtendPublication(ListingLifecyclePolicy.PublicationPeriod, paidAt);

        Assert.Equal(published, property.PublishedAt);
        Assert.Equal(paidAt, property.RenewedAt);
        Assert.Equal("renewed", property.DisplayDateKind);
        Assert.Equal(paidAt, property.DisplayDate);
    }

    [Fact]
    public void SecondExtension_MovesRenewedAtForward_ButNotPublishedAt()
    {
        var property = Live();
        var published = property.PublishedAt;
        var first = DateTime.UtcNow;
        var second = first.AddDays(20);

        property.ExtendPublication(ListingLifecyclePolicy.PublicationPeriod, first);
        property.ExtendPublication(ListingLifecyclePolicy.PublicationPeriod, second);

        Assert.Equal(published, property.PublishedAt);
        Assert.Equal(second, property.RenewedAt);
    }

    [Fact]
    public void ExpiryAndRevivalByExtension_KeepsPublishedAt_AndRenews()
    {
        var property = Live();
        var published = property.PublishedAt;
        property.ExpiresAt = DateTime.UtcNow.AddDays(-1);
        property.MarkExpired();
        var paidAt = DateTime.UtcNow;

        property.ExtendPublication(ListingLifecyclePolicy.PublicationPeriod, paidAt);

        Assert.Equal(published, property.PublishedAt);
        Assert.Equal(paidAt, property.RenewedAt);
    }

    [Fact]
    public void AdminTakeDownAndRestore_IsNotARenewal()
    {
        var property = Live();
        var published = property.PublishedAt;

        property.TakeDown(Guid.NewGuid(), "مخالفة");
        property.RestoreFromTakeDown();

        Assert.Equal(published, property.PublishedAt);
        Assert.Null(property.RenewedAt);
    }

    [Fact]
    public void LegacyListingWithoutDates_ShowsNoInventedDate()
    {
        var property = Draft();

        Assert.Null(property.DisplayDate);
        var dto = PropertyMapper.ToDto(property);
        Assert.Null(dto.DisplayDate);
        Assert.Null(dto.RenewedAt);
    }

    [Fact]
    public void Dto_CarriesBothDatesAndTheDisplayChoice()
    {
        var property = Live();
        var paidAt = DateTime.UtcNow.AddHours(1);
        property.ExtendPublication(ListingLifecyclePolicy.PublicationPeriod, paidAt);

        var dto = PropertyMapper.ToDto(property);

        Assert.Equal(property.PublishedAt, dto.PublishedAt);
        Assert.Equal(paidAt, dto.RenewedAt);
        Assert.Equal(paidAt, dto.DisplayDate);
        Assert.Equal("renewed", dto.DisplayDateKind);
    }
}
