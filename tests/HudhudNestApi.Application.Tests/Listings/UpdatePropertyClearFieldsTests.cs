using HudhudNestApi.Application.Agencies.Interfaces;
using System.Text.Json;
using System.Text.Json.Serialization;
using ValidationException = HudhudNestApi.Application.Common.Exceptions.ValidationException;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using HudhudNestApi.Application.Common.DTOs;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Commands.UpdateProperty;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;

using HudhudNestApi.Application.Listings.Validators;
using HudhudNestApi.Domain.Listings.Enums;

namespace HudhudNestApi.Application.Tests.Listings;


/// <summary>
/// null in PUT /api/properties/{id} means "keep", so an owner had no way to remove additional costs, an
/// availability date and the other optional fields once entered (consistency audit P3-1). ClearFields
/// names the fields to empty.
/// </summary>
public sealed class UpdatePropertyClearFieldsTests
{
    private static readonly JsonSerializerOptions BodyOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private static (UpdatePropertyCommandHandler Sut, Property Property, Guid OwnerId, Mock<IPropertyRepository> Repo) Build()
    {
        var ownerId = Guid.NewGuid();
        var property = Property.Create("شقة للإيجار", "وصف الشقة", ownerId, ListingType.ForRent);

        var ownership = new Mock<IPropertyOwnershipService>();
        ownership
            .Setup(x => x.GetOwnedPropertyOrThrowAsync(property.Id, ownerId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(property);

        var lookups = new Mock<ICommonLookupService>();

        var repo = new Mock<IPropertyRepository>();
        var sut = new UpdatePropertyCommandHandler(
            repo.Object,
            ownership.Object,
            Mock.Of<IPropertyPriceHistoryRepository>(),
            Mock.Of<IUnitOfWork>(),
            Mock.Of<INotificationService>(),
            Mock.Of<ILocationSuggestionService>(),
            Mock.Of<ILocationHierarchyChecker>(),
            lookups.Object,
            Mock.Of<IPublisher>(),
            NullLogger<UpdatePropertyCommandHandler>.Instance,
            Mock.Of<IListingQuotaGuard>(),
            Mock.Of<IAgencyRepository>());

        return (sut, property, ownerId, repo);
    }

    private static UpdatePropertyCommand Body(string json, Guid propertyId, Guid ownerId)
        => JsonSerializer.Deserialize<UpdatePropertyCommand>(json, BodyOptions)! with { PropertyId = propertyId, RequestingUserId = ownerId };

    private static void Fill(Property p)
    {
        p.Deposit = 500m;
        p.AdditionalCosts = 120m;
        p.Floor = 3;
        p.TotalFloors = 6;
        p.AvailableFrom = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        p.RentalStartDate = new DateOnly(2026, 12, 1);
        p.RentalEndDate = new DateOnly(2027, 12, 1);
        p.RentalDurationType = RentalDurationType.OneYear;
    }

    [Fact]
    public async Task Named_fields_are_emptied()
    {
        var (sut, property, ownerId, _) = Build();
        Fill(property);

        await sut.Handle(Body("""
            { "clearFields": ["deposit", "AdditionalCosts", "floor", "totalFloors", "availableFrom",
                              "rentalStartDate", "rentalEndDate", "rentalDurationType"] }
            """, property.Id, ownerId), CancellationToken.None);

        Assert.Null(property.Deposit);
        Assert.Null(property.AdditionalCosts);
        Assert.Null(property.Floor);
        Assert.Null(property.TotalFloors);
        Assert.Null(property.AvailableFrom);
        Assert.Null(property.RentalStartDate);
        Assert.Null(property.RentalEndDate);
        Assert.Null(property.RentalDurationType);
    }

    [Fact]
    public async Task Null_without_ClearFields_still_keeps_the_stored_values()
    {
        var (sut, property, ownerId, _) = Build();
        Fill(property);

        await sut.Handle(Body("""{ "additionalCosts": null, "availableFrom": null, "floor": null }""", property.Id, ownerId), CancellationToken.None);

        Assert.Equal(120m, property.AdditionalCosts);
        Assert.NotNull(property.AvailableFrom);
        Assert.Equal(3, property.Floor);
    }

    [Fact]
    public async Task Only_the_named_fields_change()
    {
        var (sut, property, ownerId, _) = Build();
        Fill(property);

        await sut.Handle(Body("""{ "clearFields": ["availableFrom"] }""", property.Id, ownerId), CancellationToken.None);

        Assert.Null(property.AvailableFrom);
        Assert.Equal(120m, property.AdditionalCosts);
        Assert.Equal(500m, property.Deposit);
    }

    [Theory]
    [InlineData("""{ "clearFields": ["coldRent"] }""")]
    [InlineData("""{ "clearFields": ["title"] }""")]
    [InlineData("""{ "clearFields": [null] }""")]
    [InlineData("""{ "clearFields": ["additionalCosts"], "additionalCosts": 50 }""")]
    public void The_validator_refuses_unknown_names_and_a_value_with_a_clear(string json)
    {
        var command = Body(json, Guid.NewGuid(), Guid.NewGuid());

        var result = new UpdatePropertyCommandValidator().Validate(command);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == "ClearFields");
    }

    [Fact]
    public void The_validator_accepts_known_names_in_any_case()
    {
        var command = Body("""{ "clearFields": ["ADDITIONALCOSTS", "availableFrom"] }""", Guid.NewGuid(), Guid.NewGuid());

        Assert.True(new UpdatePropertyCommandValidator().Validate(command).IsValid);
    }
}
