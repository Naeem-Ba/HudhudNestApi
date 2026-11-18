using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.DTOs;
using HudhudNestApi.Application.Valuation.Commands.CreateValuationInquiry;
using HudhudNestApi.Domain.Enums;
using Moq;

namespace HudhudNestApi.Application.Tests.Valuation;

/// <summary>
/// Valuation audit 2026-11-17 (P0): without a property type and a size the estimate mixed villas, flats and land of
/// any size, and "for rent and sale" matched almost no listing. These are now refused before anything is computed.
/// </summary>
public sealed class CreateValuationInquiryCommandValidatorTests
{
    private static readonly CreateValuationInquiryCommandValidator Validator = CreateValidator();

    private static CreateValuationInquiryCommandValidator CreateValidator()
    {
        var locations = new Mock<ILocationHierarchyChecker>();
        locations
            .Setup(x => x.IsConsistentAsync(It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var lookups = new Mock<ICommonLookupService>();
        lookups
            .Setup(x => x.GetPropertyTypeCatalogAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PropertyTypeLookupDto(2, "t", "ن", "t", "Residential", null)]);

        return new CreateValuationInquiryCommandValidator(locations.Object, lookups.Object);
    }

    private static CreateValuationInquiryCommand Valid() => new(
        RequesterId: null, GovernorateId: 1, DistrictId: null, NeighborhoodId: null,
        PropertyTypeId: 2, Area: 120m, Rooms: null, RequestType: ListingType.ForSale);

    [Fact]
    public async Task AValidRequest_Passes()
    {
        Assert.True((await Validator.ValidateAsync(Valid())).IsValid);
        Assert.True((await Validator.ValidateAsync(Valid() with { RequestType = ListingType.ForRent, CurrencyCode = "syp" })).IsValid);
    }

    [Fact]
    public async Task PropertyType_IsRequired()
    {
        var result = await Validator.ValidateAsync(Valid() with { PropertyTypeId = null });

        Assert.Contains(result.Errors, e => e.PropertyName == nameof(CreateValuationInquiryCommand.PropertyTypeId));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(100_001)]
    public async Task Area_IsRequired_AndBounded(int? area)
    {
        var result = await Validator.ValidateAsync(Valid() with { Area = area });

        Assert.Contains(result.Errors, e => e.PropertyName == nameof(CreateValuationInquiryCommand.Area));
    }

    [Fact]
    public async Task RentAndSaleTogether_IsRefused()
    {
        var result = await Validator.ValidateAsync(Valid() with { RequestType = ListingType.ForRentAndSale });

        Assert.Contains(result.Errors, e => e.PropertyName == nameof(CreateValuationInquiryCommand.RequestType));
    }

    [Fact]
    public async Task AnUnsupportedCurrency_IsRefused()
    {
        var result = await Validator.ValidateAsync(Valid() with { CurrencyCode = "GBP" });

        Assert.Contains(result.Errors, e => e.PropertyName == nameof(CreateValuationInquiryCommand.CurrencyCode));
    }
}
