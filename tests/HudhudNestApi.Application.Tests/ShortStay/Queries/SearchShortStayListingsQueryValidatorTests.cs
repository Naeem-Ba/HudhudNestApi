using HudhudNestApi.Application.ShortStay.DTOs;
using HudhudNestApi.Application.ShortStay.Queries.SearchShortStayListings;
using HudhudNestApi.Domain.ShortStay;

namespace HudhudNestApi.Application.Tests.ShortStay.Queries;

/// <summary>The rules the short-stay search refuses before it reaches the database (search audit S15 and the new filters).</summary>
public sealed class SearchShortStayListingsQueryValidatorTests
{
    private static readonly DateOnly Today = ShortStayBookingPolicy.LocalToday();

    private static bool IsValid(ShortStayListingSearchFilter filter)
        => new SearchShortStayListingsQueryValidator().Validate(new SearchShortStayListingsQuery(filter)).IsValid;

    [Fact]
    public void AnEmptyFilterIsValid() => Assert.True(IsValid(new ShortStayListingSearchFilter()));

    [Theory]
    [InlineData(null, true)]
    [InlineData(1, true)]
    [InlineData(100, true)]
    [InlineData(0, false)]
    [InlineData(-4, false)]
    [InlineData(101, false)]
    public void Guests_MustBeAtLeastOne(int? guests, bool valid)
        => Assert.Equal(valid, IsValid(new ShortStayListingSearchFilter { Guests = guests }));

    [Theory]
    [InlineData(0, true)]
    [InlineData(50, true)]
    [InlineData(-1, false)]
    [InlineData(51, false)]
    public void MinBedrooms_IsBounded(int bedrooms, bool valid)
        => Assert.Equal(valid, IsValid(new ShortStayListingSearchFilter { MinBedrooms = bedrooms }));

    [Theory]
    [InlineData(null, true)]
    [InlineData("USD", true)]
    [InlineData("syp", true)]
    [InlineData("EUR", true)]
    [InlineData("XXX", false)]
    [InlineData("TRY", false)]
    [InlineData("US", false)]
    public void CurrencyCode_MustBeASearchCurrency(string? code, bool valid)
        => Assert.Equal(valid, IsValid(new ShortStayListingSearchFilter { CurrencyCode = code }));

    [Theory]
    [InlineData(null, true)]
    [InlineData("price", true)]
    [InlineData("NEWEST", true)]
    [InlineData("rating", false)]
    [InlineData("price; drop table", false)]
    public void SortBy_IsOneOfTheKnownKeys(string? sort, bool valid)
        => Assert.Equal(valid, IsValid(new ShortStayListingSearchFilter { SortBy = sort }));

    [Fact]
    public void SearchTerm_IsBoundedAndHasNoControlCharacters()
    {
        Assert.True(IsValid(new ShortStayListingSearchFilter { SearchTerm = new string('أ', 200) }));
        Assert.False(IsValid(new ShortStayListingSearchFilter { SearchTerm = new string('أ', 201) }));
        Assert.False(IsValid(new ShortStayListingSearchFilter { SearchTerm = "شقة\0" }));
    }

    [Fact]
    public void AtMostTwentyAmenities()
    {
        Assert.True(IsValid(new ShortStayListingSearchFilter { AmenityIds = Enumerable.Range(0, 20).Select(_ => Guid.NewGuid()).ToList() }));
        Assert.False(IsValid(new ShortStayListingSearchFilter { AmenityIds = Enumerable.Range(0, 21).Select(_ => Guid.NewGuid()).ToList() }));
    }

    [Fact]
    public void ADateSearchCannotStartFurtherAheadThanABookingMay()
    {
        var limit = Today.AddDays(ShortStayBookingPolicy.MaxAdvanceDays);
        Assert.True(IsValid(new ShortStayListingSearchFilter { CheckIn = limit, CheckOut = limit.AddDays(2) }));
        Assert.False(IsValid(new ShortStayListingSearchFilter { CheckIn = limit.AddDays(1), CheckOut = limit.AddDays(3) }));
    }

    [Fact]
    public void TheEarlierDateRulesStillHold()
    {
        Assert.False(IsValid(new ShortStayListingSearchFilter { CheckIn = Today.AddDays(3) }));                                    // one-sided
        Assert.False(IsValid(new ShortStayListingSearchFilter { CheckIn = Today.AddDays(5), CheckOut = Today.AddDays(4) }));       // reversed
        Assert.False(IsValid(new ShortStayListingSearchFilter { CheckIn = Today.AddDays(-5), CheckOut = Today.AddDays(2) }));      // in the past
        Assert.False(IsValid(new ShortStayListingSearchFilter { CheckIn = Today.AddDays(1), CheckOut = Today.AddDays(400) }));     // over a year
        Assert.True(IsValid(new ShortStayListingSearchFilter { CheckIn = Today.AddDays(1), CheckOut = Today.AddDays(4) }));
    }
}
