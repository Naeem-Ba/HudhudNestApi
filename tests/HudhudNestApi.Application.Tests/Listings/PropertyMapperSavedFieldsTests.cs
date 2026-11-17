using HudhudNestApi.Application.Listings.Mappers;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;

namespace HudhudNestApi.Application.Tests.Listings;

/// <summary>
/// Full consistency audit 2026-11-16: the listing form saves AdditionalCosts and AvailableFrom, but PropertyDto
/// did not return them, so the detail page never showed them and the edit form opened with them empty.
/// </summary>
public sealed class PropertyMapperSavedFieldsTests
{
    [Fact(DisplayName = "PropertyDto returns the stored additional costs and available-from date")]
    public void ToDto_ReturnsAdditionalCostsAndAvailableFrom()
    {
        var property = Property.Create("Flat", "A flat to rent", Guid.NewGuid(), ListingType.ForRent);
        property.AdditionalCosts = 150m;
        property.AvailableFrom = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);

        var dto = PropertyMapper.ToDto(property);

        Assert.Equal(150m, dto.AdditionalCosts);
        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), dto.AvailableFrom);
    }

    [Fact(DisplayName = "PropertyDto leaves both fields null when the owner did not fill them")]
    public void ToDto_LeavesUnsetFieldsNull()
    {
        var property = Property.Create("Flat", "A flat to rent", Guid.NewGuid(), ListingType.ForRent);

        var dto = PropertyMapper.ToDto(property);

        Assert.Null(dto.AdditionalCosts);
        Assert.Null(dto.AvailableFrom);
    }
}
