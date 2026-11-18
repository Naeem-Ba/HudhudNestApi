using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Listings.Enums;
using HudhudNestApi.Infrastructure.Pricing;

namespace HudhudNestApi.Architecture.Tests.Persistence;

/// <summary>
/// Which listings feed the area price statistics (and therefore every valuation estimate). Runs the real rule
/// over an in-memory list, like PropertySortOrderTests: it checks the rule itself, not its SQL translation.
/// </summary>
public sealed class AreaPriceSampleFilterTests
{
    private static readonly DateTime Now = new(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Keeps_ALiveListingMeasuredInSquareMetres()
    {
        var flat = Listing();

        Assert.Equal([flat], Filter([flat]));
    }

    [Theory]
    [InlineData(AreaUnit.Dunum)]
    [InlineData(AreaUnit.Qasabah)]
    [InlineData(AreaUnit.Hectare)]
    public void Drops_AListingWhoseAreaIsNotInSquareMetres(AreaUnit unit)
    {
        // A 3-dunum plot is about 3000 m²; read as "3 m²" it would poison the price per m².
        var plot = Listing(area: 3m, unit: unit);
        var flat = Listing();

        Assert.Equal([flat], Filter([plot, flat]));
    }

    [Fact]
    public void Drops_AListingWithoutAreaOrGovernorate()
    {
        var noArea = Listing();
        noArea.Area = null;
        var noGovernorate = Listing();
        noGovernorate.GovernorateId = null;

        Assert.Empty(Filter([noArea, noGovernorate]));
    }

    [Fact]
    public void Drops_AnUnpublishedListing()
    {
        Assert.Empty(Filter([Listing(isPublished: false)]));
    }

    private static List<Property> Filter(IEnumerable<Property> listings) =>
        AreaPriceStatsHostedService.ApplySampleFilter(listings.AsQueryable(), Now).ToList();

    private static Property Listing(decimal area = 100m, AreaUnit unit = AreaUnit.SquareMeter, bool isPublished = true)
    {
        var property = Property.Create(
            title: "Area price sample fixture",
            description: "Used only by AreaPriceSampleFilterTests",
            ownerId: Guid.NewGuid(),
            listingType: ListingType.ForSale,
            countryCode: "SY",
            currencyCode: "USD",
            isPublished: isPublished);

        property.GovernorateId = 1;
        property.Area = area;
        property.AreaUnit = unit;
        property.PurchasePrice = 100_000m;
        return property;
    }
}
