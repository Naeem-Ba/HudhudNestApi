using Moq;
using HudhudNestApi.Application.Ai;
using HudhudNestApi.Application.Ai.Intent;
using HudhudNestApi.Application.Ai.Search;
using HudhudNestApi.Application.Common.DTOs;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.DTOs;
using HudhudNestApi.Application.Locations;
using HudhudNestApi.Domain.Enums;

namespace HudhudNestApi.Application.Tests.Ai;

public sealed class AiCardsTests
{
    private static PropertyDto Listing(string type, decimal? sale = null, decimal? rent = null, string currency = "USD",
        decimal? area = 100, string unit = "SquareMeter") => new()
        {
            Id = Guid.NewGuid(),
            Title = "T",
            ListingType = type,
            PurchasePrice = sale,
            ColdRent = rent,
            CurrencyCode = currency,
            Area = area,
            AreaUnit = unit,
            City = "Damascus",
            NeighborhoodText = "Mezzeh",
            FurnishingStatus = "Unknown"
        };

    [Fact]
    public void Card_uses_the_price_of_the_listing_type()
    {
        Assert.Equal((100_000m, "Purchase"), AiCards.PriceOf(Listing("ForSale", sale: 100_000m, rent: 500m), null));
        Assert.Equal((500m, "ColdRent"), AiCards.PriceOf(Listing("ForRent", sale: 100_000m, rent: 500m), null));
        Assert.Equal((500m, "ColdRent"), AiCards.PriceOf(Listing("Both", sale: 100_000m, rent: 500m), "ForRent"));
        Assert.Equal((100_000m, "Purchase"), AiCards.PriceOf(Listing("Both", sale: 100_000m, rent: 500m), null));
    }

    [Fact]
    public void Card_place_and_no_contact_fields()
    {
        var card = AiCards.ToCard(Listing("ForSale", sale: 1m));
        Assert.Equal("Mezzeh · Damascus", card.PlaceLabel);
        Assert.Null(card.Agency);
        var names = typeof(AiPropertyCard).GetProperties().Select(p => p.Name).ToList();
        Assert.DoesNotContain(names, n => n.Contains("Phone", StringComparison.OrdinalIgnoreCase)
                                          || n.Contains("Email", StringComparison.OrdinalIgnoreCase)
                                          || n.Contains("Owner", StringComparison.OrdinalIgnoreCase)
                                          || n.Contains("Latitude", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Comparison_marks_mixed_currencies_and_units_as_not_comparable()
    {
        var c = AiCards.Compare([Listing("ForSale", sale: 100_000m), Listing("ForSale", sale: 900_000_000m, currency: "SYP", unit: "Dunam")]);
        var price = c.Rows.Single(r => r.Key == "price");
        var area = c.Rows.Single(r => r.Key == "area");
        var perM2 = c.Rows.Single(r => r.Key == "pricePerSquareMeter");
        Assert.False(price.Comparable);
        Assert.Equal("CURRENCY_DIFFERS", price.Note);
        Assert.False(area.Comparable);
        Assert.Equal("UNITS_DIFFER", area.Note);
        Assert.All(perM2.Values, Assert.Null);
    }

    [Fact]
    public void Comparison_computes_price_per_square_metre_for_like_listings()
    {
        var c = AiCards.Compare([Listing("ForSale", sale: 100_000m, area: 100), Listing("ForSale", sale: 150_000m, area: 120)]);
        var perM2 = c.Rows.Single(r => r.Key == "pricePerSquareMeter");
        Assert.True(perM2.Comparable);
        Assert.Equal(["1000", "1250"], perM2.Values);
    }
}

public sealed class AiSearchPlannerTests
{
    private static LocationDto Place(int id, string ar, string en) =>
        new(id, "City", 1, "SY", en, ar, en, null, null, null,
            [new LocationNodeDto(1, "Governorate", "دمشق", "Damascus", null), new LocationNodeDto(id, "City", ar, en, null)],
            new LegacyLocationIds(null, null, null));

    private static AiSearchPlanner Planner(params LocationDto[] places)
    {
        var catalog = new Mock<ILocationCatalog>();
        catalog.Setup(c => c.SearchAsync(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<IReadOnlyList<string>?>(), It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LocationSearchResultDto(places, places.Length));
        var lookups = new Mock<ICommonLookupService>();
        lookups.Setup(l => l.GetPropertyTypeCatalogAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PropertyTypeLookupDto(7, "apartment", "شقة", "Apartment", "Residential", null)]);
        return new AiSearchPlanner(catalog.Object, lookups.Object);
    }

    [Theory(DisplayName = "Place labels follow the interface language; Turkish and German fall back to English")]
    [InlineData("tr", "Mezze, Şam")]
    [InlineData("de", "Mezzeh, Damaskus")]
    [InlineData("en", "Mezzeh, Damascus")]
    [InlineData("ar", "المزة، دمشق")]
    public void LabelOf_follows_the_language(string language, string expected)
    {
        var place = new LocationDto(42, "District", 1, "SY", "المزة", "المزة", "Mezzeh", null, null, null,
            [new LocationNodeDto(1, "Governorate", "دمشق", "Damascus", "Damaskus", NameTr: "Şam"), new LocationNodeDto(42, "District", "المزة", "Mezzeh", null, NameTr: language == "tr" ? "Mezze" : null)],
            new LegacyLocationIds(null, null, null), NameTr: "Mezze");
        if (language == "de") Assert.Equal(expected, AiSearchPlanner.LabelOf(place with { NameTr = null }, language));
        else Assert.Equal(expected, AiSearchPlanner.LabelOf(place, language));
    }

    [Fact(DisplayName = "A Turkish label without Turkish names uses English")]
    public void LabelOf_turkish_falls_back_to_english() =>
        Assert.Equal("Mezzeh, Damascus", AiSearchPlanner.LabelOf(Place(42, "المزة", "Mezzeh"), "tr"));

    [Fact]
    public async Task Resolves_place_and_type_from_the_catalogs()
    {
        var intent = new RuleBasedIntentExtractor().Extract("شقة للإيجار بالمزة");
        var f = await Planner(Place(42, "المزة", "Mezzeh")).PlanAsync(intent, null, "ar", default);
        Assert.Equal(42, f.LocationId);
        Assert.Equal("المزة، دمشق", f.PlaceLabel);
        Assert.Equal(7, f.PropertyTypeId);
        Assert.Equal("ForRent", f.ListingType);
        Assert.Null(f.PlaceText);
    }

    [Fact]
    public async Task Unknown_marked_place_becomes_text_search()
    {
        var intent = new RuleBasedIntentExtractor().Extract("شقة في الشعلان");
        var f = await Planner().PlanAsync(intent, null, "ar", default);
        Assert.Null(f.LocationId);
        Assert.Equal("شعلان", f.PlaceText);
    }

    [Fact]
    public async Task Follow_up_refines_the_previous_search()
    {
        var previous = new AiUnderstoodFilter { ListingType = "ForRent", LocationId = 42, PlaceLabel = "المزة", MaxPrice = 500, CurrencyCode = "USD" };
        var intent = new RuleBasedIntentExtractor().Extract("ومو أرضي");
        var f = await Planner().PlanAsync(intent, previous, "ar", default);
        Assert.Equal(42, f.LocationId);
        Assert.Equal(500m, f.MaxPrice);
        Assert.Equal(1, f.FloorFrom);
    }

    [Fact]
    public async Task New_place_starts_a_new_search()
    {
        var previous = new AiUnderstoodFilter { ListingType = "ForRent", LocationId = 42, MaxPrice = 500, CurrencyCode = "USD" };
        var intent = new RuleBasedIntentExtractor().Extract("شقة للبيع في حلب الجديدة بسعر 60 ألف دولار");
        var f = await Planner(Place(9, "حلب الجديدة", "New Aleppo")).PlanAsync(intent, previous, "en", default);
        Assert.Equal(9, f.LocationId);
        Assert.Equal("ForSale", f.ListingType);
        Assert.Equal(60_000m, f.MaxPrice);
    }

    [Fact]
    public void Sanitize_orders_ranges_and_drops_inconsistent_values()
    {
        var f = AiSearchPlanner.Sanitize(new AiUnderstoodFilter
        {
            ListingType = "Bogus",
            MinPrice = 900,
            MaxPrice = 100,
            CurrencyCode = "USD",
            MinRooms = 999,
            FloorFrom = 2,
            FloorMode = "Highest",
            SortBy = "Price",
            Keywords = new string('x', 500)
        });
        Assert.Null(f.ListingType);
        Assert.Equal(100m, f.MinPrice);
        Assert.Equal(900m, f.MaxPrice);
        Assert.Equal(50, f.MinRooms);
        Assert.Null(f.FloorFrom);
        Assert.Equal("Highest", f.FloorMode);
        Assert.Null(f.SortBy);             // a price sort needs sale or rent
        Assert.Equal(200, f.Keywords!.Length);
    }

    [Fact]
    public void Client_supplied_filter_cannot_produce_an_invalid_search()
    {
        var hostile = AiSearchPlanner.Sanitize(new AiUnderstoodFilter { CurrencyCode = "'; DROP TABLE", MaxPrice = 5, SortBy = "Owner.Email" });
        var dto = AiSearchPlanner.ToFilter(hostile, 5);
        Assert.True(new HudhudNestApi.Application.Properties.Validators.PropertyFilterDtoValidator().Validate(dto).IsValid);
        Assert.Equal("CreatedAt", dto.SortBy);
    }

    [Fact]
    public void Search_url_uses_the_search_page_parameter_names()
    {
        var f = new AiUnderstoodFilter
        {
            ListingType = "ForRent",
            LocationId = 42,
            MaxPrice = 500,
            CurrencyCode = "USD",
            PlaceText = "باب توما",
            Keywords = "furnished",
            SortBy = "Price",
            SortDescending = false
        };
        var url = AiSearchPlanner.ToSearchUrl(f);
        Assert.StartsWith("/properties?search=furnished&listingType=ForRent&maxPrice=500&currency=USD&sort=Price", url);
        Assert.Contains("locationId=42", url);
        Assert.Contains("placeText=" + Uri.EscapeDataString("باب توما"), url);
        Assert.True(AiSearchPlanner.SearchUrlCovers(f));
        Assert.Equal("/properties", AiSearchPlanner.ToSearchUrl(new AiUnderstoodFilter()));
    }

    [Fact]
    public void Search_url_reports_filters_the_page_cannot_apply()
    {
        Assert.False(AiSearchPlanner.SearchUrlCovers(new AiUnderstoodFilter { MinRooms = 3 }));
        Assert.False(AiSearchPlanner.SearchUrlCovers(new AiUnderstoodFilter { HasElevator = true }));
        Assert.DoesNotContain("Rooms", AiSearchPlanner.ToSearchUrl(new AiUnderstoodFilter { MinRooms = 3 }));
    }
}
