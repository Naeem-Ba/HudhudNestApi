using FluentValidation.TestHelper;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Application.Properties.Validators;
using HudhudNestApi.Domain.Enums;

namespace HudhudNestApi.Application.Tests.Properties;

public sealed class PropertyFilterDtoValidatorTests
{
    private readonly PropertyFilterDtoValidator _validator = new();

    [Fact]
    public void DefaultFilter_ShouldPass()
    {
        var filter = new PropertyFilterDto();

        var result = _validator.TestValidate(filter);

        result.ShouldNotHaveAnyValidationErrors();
    }

    [Fact]
    public void SearchTermWithinLimit_ShouldPass()
    {
        var filter = new PropertyFilterDto { SearchTerm = "apartment damascus" };

        var result = _validator.TestValidate(filter);

        result.ShouldNotHaveValidationErrorFor(f => f.SearchTerm);
    }

    [Fact]
    public void SearchTermTooLong_ShouldFail()
    {
        var filter = new PropertyFilterDto { SearchTerm = new string('a', 201) };

        var result = _validator.TestValidate(filter);

        result.ShouldHaveValidationErrorFor(f => f.SearchTerm);
    }

    [Fact]
    public void EmptySearchTerm_ShouldPass()
    {
        // Empty/whitespace search must mean "no filter", not a validation error.
        var filter = new PropertyFilterDto { SearchTerm = "   " };

        var result = _validator.TestValidate(filter);

        result.ShouldNotHaveValidationErrorFor(f => f.SearchTerm);
    }

    [Theory]
    [InlineData("USD")]
    [InlineData("EUR")]
    [InlineData("SYP")]
    [InlineData("eur")]
    public void ValidCurrencyCode_ShouldPass(string currencyCode)
    {
        var filter = new PropertyFilterDto { CurrencyCode = currencyCode };

        var result = _validator.TestValidate(filter);

        result.ShouldNotHaveValidationErrorFor(f => f.CurrencyCode);
    }

    [Theory(DisplayName = "Only the dollar, the euro and the Syrian pound can be searched by")]
    [InlineData("TRY")]
    [InlineData("AED")]
    [InlineData("GBP")]
    [InlineData("XXX")]
    public void CurrencyOutsideTheSearchSet_ShouldFail(string currencyCode)
    {
        var result = _validator.TestValidate(new PropertyFilterDto { CurrencyCode = currencyCode });

        result.ShouldHaveValidationErrorFor(f => f.CurrencyCode).WithErrorMessage("CurrencyCode must be one of USD, EUR, SYP.");
    }

    [Fact]
    public void CurrencyCodeWrongLength_ShouldFail()
    {
        var filter = new PropertyFilterDto { CurrencyCode = "US" };

        var result = _validator.TestValidate(filter);

        result.ShouldHaveValidationErrorFor(f => f.CurrencyCode);
    }

    [Fact]
    public void MinPriceGreaterThanMaxPrice_ShouldFail()
    {
        var filter = new PropertyFilterDto { MinPrice = 500, MaxPrice = 100 };

        var result = _validator.TestValidate(filter);

        result.ShouldHaveValidationErrors();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void PageSizeOutOfRange_ShouldFail(int pageSize)
    {
        var filter = new PropertyFilterDto { PageSize = pageSize };

        var result = _validator.TestValidate(filter);

        result.ShouldHaveValidationErrorFor(f => f.PageSize);
    }

    // -- QA Phase 7 hardening ------------------------------------------------------------

    [Theory(DisplayName = "A NUL character in a free-text filter is refused instead of reaching PostgreSQL (P7-D03)")]
    [InlineData(nameof(PropertyFilterDto.SearchTerm))]
    [InlineData(nameof(PropertyFilterDto.City))]
    [InlineData(nameof(PropertyFilterDto.Region))]
    public void NulInText_ShouldFail(string property)
    {
        var filter = new PropertyFilterDto();
        typeof(PropertyFilterDto).GetProperty(property)!.SetValue(filter, "a\0b");

        var result = _validator.TestValidate(filter);

        result.ShouldHaveValidationErrorFor(property);
    }

    [Fact(DisplayName = "Tabs, newlines and Arabic text are still accepted in a search term")]
    public void OrdinaryText_ShouldPass()
    {
        var filter = new PropertyFilterDto { SearchTerm = "شقة\tمفروشة\nقرب الجامعة" };

        _validator.TestValidate(filter).ShouldNotHaveValidationErrorFor(f => f.SearchTerm);
    }

    [Theory(DisplayName = "A page beyond the result depth cap is refused, including int.MaxValue (P7-D03)")]
    [InlineData(2147483647, 20)]
    [InlineData(501, 20)]
    [InlineData(101, 100)]
    public void PageBeyondDepthCap_ShouldFail(int page, int pageSize)
    {
        var filter = new PropertyFilterDto { Page = page, PageSize = pageSize };

        var result = _validator.TestValidate(filter);

        result.ShouldHaveValidationErrorFor("Page");
    }

    [Theory]
    [InlineData(500, 20)]
    [InlineData(100, 100)]
    [InlineData(1, 100)]
    public void PageWithinDepthCap_ShouldPass(int page, int pageSize)
    {
        var filter = new PropertyFilterDto { Page = page, PageSize = pageSize };

        _validator.TestValidate(filter).ShouldNotHaveAnyValidationErrors();
    }

    [Fact(DisplayName = "MinRooms above MaxRooms is a validation error, not a silent empty list (P7-D07)")]
    public void ReversedRooms_ShouldFail()
    {
        var filter = new PropertyFilterDto { MinRooms = 5, MaxRooms = 2 };

        _validator.TestValidate(filter).ShouldHaveValidationErrorFor("MinRooms");
    }

    [Theory(DisplayName = "A floor from 0 (ground) to 200 is accepted, including floors above the 0-50 the screen offers")]
    [InlineData(0, 0)]
    [InlineData(1, 5)]
    [InlineData(51, 120)]
    [InlineData(200, 200)]
    [InlineData(null, 7)]
    [InlineData(3, null)]
    public void ValidFloors_ShouldPass(int? from, int? to)
    {
        _validator.TestValidate(new PropertyFilterDto { FloorFrom = from, FloorTo = to }).ShouldNotHaveAnyValidationErrors();
    }

    [Theory(DisplayName = "A negative floor or one above 200 is refused (the model has no basements)")]
    [InlineData(-1, null)]
    [InlineData(null, -5)]
    [InlineData(201, null)]
    [InlineData(null, 1000)]
    public void FloorsOutOfRange_ShouldFail(int? from, int? to)
    {
        var result = _validator.TestValidate(new PropertyFilterDto { FloorFrom = from, FloorTo = to });

        if (from.HasValue) result.ShouldHaveValidationErrorFor(f => f.FloorFrom);
        if (to.HasValue) result.ShouldHaveValidationErrorFor(f => f.FloorTo);
    }

    [Fact(DisplayName = "FloorFrom above FloorTo is a validation error, not a silent empty list")]
    public void ReversedFloors_ShouldFail()
    {
        _validator.TestValidate(new PropertyFilterDto { FloorFrom = 6, FloorTo = 2 }).ShouldHaveValidationErrorFor("FloorFrom");
    }

    [Theory(DisplayName = "Highest / lowest available floor cannot be combined with an explicit floor or range")]
    [InlineData(FloorMode.Highest, 1, null)]
    [InlineData(FloorMode.Lowest, null, 4)]
    public void FloorModeWithExplicitFloor_ShouldFail(FloorMode mode, int? from, int? to)
    {
        _validator.TestValidate(new PropertyFilterDto { FloorMode = mode, FloorFrom = from, FloorTo = to })
            .ShouldHaveValidationErrorFor("FloorMode");
    }

    [Theory(DisplayName = "Highest / lowest available floor alone is valid; an undefined mode is not")]
    [InlineData(FloorMode.Highest, true)]
    [InlineData(FloorMode.Lowest, true)]
    [InlineData((FloorMode)9, false)]
    public void FloorModeAlone(FloorMode mode, bool valid)
    {
        var result = _validator.TestValidate(new PropertyFilterDto { FloorMode = mode });

        if (valid) result.ShouldNotHaveAnyValidationErrors();
        else result.ShouldHaveValidationErrorFor(f => f.FloorMode);
    }

    [Fact(DisplayName = "MinArea above MaxArea is a validation error, not a silent empty list (P7-D07)")]
    public void ReversedArea_ShouldFail()
    {
        var filter = new PropertyFilterDto { MinArea = 300, MaxArea = 100 };

        _validator.TestValidate(filter).ShouldHaveValidationErrorFor("MinArea");
    }

    [Theory(DisplayName = "Ordering by price needs a side of the market (P7-D02)")]
    [InlineData(null)]
    [InlineData(ListingType.ForRentAndSale)]
    public void PriceSortWithoutSaleOrRent_ShouldFail(ListingType? listingType)
    {
        var filter = new PropertyFilterDto { SortBy = "Price", ListingType = listingType };

        _validator.TestValidate(filter).ShouldHaveValidationErrorFor("SortBy");
    }

    [Theory]
    [InlineData(ListingType.ForSale)]
    [InlineData(ListingType.ForRent)]
    public void PriceSortWithSaleOrRent_ShouldPass(ListingType listingType)
    {
        var filter = new PropertyFilterDto { SortBy = "price", ListingType = listingType };

        _validator.TestValidate(filter).ShouldNotHaveAnyValidationErrors();
    }
}
