using MediatR;
using Moq;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Commands.ChangePropertyStatus;
using HudhudNestApi.Application.Listings.Commands.UpdateProperty;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Application.Listings.Validators;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Users.Entities;

namespace HudhudNestApi.Application.Tests.Listings;

/// <summary>
/// Listing status control (owner request 2026-11-18): the status must fit what the listing offers,
/// an undefined value is refused, and the office owner may change the status of an agent's listing.
/// </summary>
public sealed class ListingStatusControlTests
{
    // ── Status vs listing type ─────────────────────────────────────

    [Theory]
    [InlineData(ListingType.ForSale, PropertyStatus.Sold, true)]
    [InlineData(ListingType.ForSale, PropertyStatus.Rented, false)]
    [InlineData(ListingType.ForRent, PropertyStatus.Rented, true)]
    [InlineData(ListingType.ForRent, PropertyStatus.Sold, false)]
    [InlineData(ListingType.ForRentAndSale, PropertyStatus.Sold, true)]
    [InlineData(ListingType.ForRentAndSale, PropertyStatus.Rented, true)]
    [InlineData(ListingType.ForRent, PropertyStatus.Reserved, true)]
    [InlineData(ListingType.ForSale, PropertyStatus.Reserved, true)]
    [InlineData(ListingType.ForSale, PropertyStatus.Archived, true)]
    [InlineData(ListingType.ForRent, PropertyStatus.Available, true)]
    public void Status_fits_listing_type(ListingType type, PropertyStatus status, bool fits)
        => Assert.Equal(fits, Property.StatusFitsListingType(status, type));

    [Fact]
    public void A_rental_listing_cannot_be_marked_Sold()
    {
        var property = Property.Create("شقة للإيجار", "وصف", Guid.NewGuid(), ListingType.ForRent, isPublished: true);

        var ex = Assert.Throws<InvalidStateTransitionException>(() => property.EnsureOwnerMayChangeStatusTo(PropertyStatus.Sold));

        Assert.Equal(Property.StatusNotForListingTypeCode, ex.Code);
    }

    [Fact]
    public void A_sale_listing_cannot_be_marked_Rented()
    {
        var property = Property.Create("شقة للبيع", "وصف", Guid.NewGuid(), ListingType.ForSale, isPublished: true);

        var ex = Assert.Throws<InvalidStateTransitionException>(() => property.EnsureOwnerMayChangeStatusTo(PropertyStatus.Rented));

        Assert.Equal(Property.StatusNotForListingTypeCode, ex.Code);
    }

    [Fact]
    public void An_older_mismatching_status_sent_back_unchanged_is_not_refused()
    {
        var property = Property.Create("شقة للبيع", "وصف", Guid.NewGuid(), ListingType.ForSale, isPublished: true);
        property.ChangeStatus(PropertyStatus.Rented); // stored before the rule existed

        property.EnsureOwnerMayChangeStatusTo(PropertyStatus.Rented);
        property.EnsureOwnerMayChangeStatusTo(PropertyStatus.Sold);
    }

    [Fact]
    public void Reserved_then_cancelled_then_sold_is_allowed_for_a_sale_listing()
    {
        var property = Property.Create("شقة للبيع", "وصف", Guid.NewGuid(), ListingType.ForSale, isPublished: true);

        foreach (var next in new[] { PropertyStatus.Reserved, PropertyStatus.Available, PropertyStatus.Reserved, PropertyStatus.Sold })
        {
            property.EnsureOwnerMayChangeStatusTo(next);
            property.ChangeStatus(next);
        }

        Assert.Equal(PropertyStatus.Sold, property.Status);
        Assert.NotNull(property.ClosedAt);
    }

    // ── Undefined status values ────────────────────────────────────

    [Fact]
    public void Update_validator_refuses_an_undefined_status()
    {
        var command = System.Text.Json.JsonSerializer.Deserialize<UpdatePropertyCommand>("{}")! with
        {
            PropertyId = Guid.NewGuid(),
            RequestingUserId = Guid.NewGuid(),
            Status = (PropertyStatus)99
        };

        var result = new UpdatePropertyCommandValidator().Validate(command);

        Assert.Contains(result.Errors, e => e.PropertyName == nameof(UpdatePropertyCommand.Status));
    }

    [Fact]
    public void Change_status_validator_refuses_an_undefined_status()
    {
        var result = new ChangePropertyStatusCommandValidator()
            .Validate(new ChangePropertyStatusCommand(Guid.NewGuid(), Guid.NewGuid(), (PropertyStatus)99));

        Assert.False(result.IsValid);
    }

    [Fact]
    public void StatusOnly_carries_nothing_but_the_status()
    {
        var command = UpdatePropertyCommand.StatusOnly(Guid.NewGuid(), Guid.NewGuid(), PropertyStatus.Reserved);

        Assert.Equal(PropertyStatus.Reserved, command.Status);
        Assert.Null(command.Title);
        Assert.Null(command.IsPublished);
        Assert.Null(command.PurchasePrice);
        Assert.Null(command.ClearFields);
        Assert.Null(command.AmenityIds);
    }

    // ── Who may change it ──────────────────────────────────────────

    private readonly Guid _agentId = Guid.NewGuid();
    private readonly Guid _officeOwnerId = Guid.NewGuid();
    private readonly Mock<IPropertyRepository> _properties = new();
    private readonly Mock<IAgencyRepository> _agencies = new();
    private readonly Mock<ISender> _sender = new();
    private readonly Mock<IAuditLogService> _audit = new();

    private (ChangePropertyStatusCommandHandler Sut, Property Property, Agency Agency) Office(bool agentStillMember = true)
    {
        var agency = Agency.Create("مكتب الهدهد", "hudhud-office", _officeOwnerId, "SY", DateTime.UtcNow);
        var property = Property.Create("شقة للبيع", "وصف", _agentId, ListingType.ForSale, isPublished: true);
        property.SetAgency(agency.Id);

        var agent = UserAccount.Create(_agentId, "Agent", "One", DateTime.UtcNow);
        if (agentStillMember)
            agent.JoinAgency(agency.Id, DateTime.UtcNow);

        _properties.Setup(x => x.GetByIdAsync(property.Id, It.IsAny<CancellationToken>())).ReturnsAsync(property);
        _agencies.Setup(x => x.GetByIdAsync(agency.Id, It.IsAny<CancellationToken>())).ReturnsAsync(agency);
        _agencies.Setup(x => x.GetUserAccountAsync(_agentId, It.IsAny<CancellationToken>())).ReturnsAsync(agent);

        return (new ChangePropertyStatusCommandHandler(_properties.Object, _agencies.Object, _sender.Object, _audit.Object), property, agency);
    }

    [Fact]
    public async Task The_publisher_changes_the_status_through_the_shared_update_rules_without_an_audit_row()
    {
        var (sut, property, _) = Office();

        var result = await sut.Handle(new ChangePropertyStatusCommand(property.Id, _agentId, PropertyStatus.Reserved), CancellationToken.None);

        Assert.False(result.ChangedByAgencyOwner);
        _sender.Verify(x => x.Send(
            It.Is<UpdatePropertyCommand>(c => c.PropertyId == property.Id && c.RequestingUserId == _agentId && c.Status == PropertyStatus.Reserved && c.Title == null),
            It.IsAny<CancellationToken>()), Times.Once);
        _audit.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task The_office_owner_changes_an_agents_listing_as_the_publisher_and_it_is_audited()
    {
        var (sut, property, _) = Office();

        var result = await sut.Handle(new ChangePropertyStatusCommand(property.Id, _officeOwnerId, PropertyStatus.Sold, "10.0.0.1"), CancellationToken.None);

        Assert.True(result.ChangedByAgencyOwner);
        _sender.Verify(x => x.Send(
            It.Is<UpdatePropertyCommand>(c => c.RequestingUserId == _agentId && c.Status == PropertyStatus.Sold),
            It.IsAny<CancellationToken>()), Times.Once);
        _audit.Verify(x => x.LogAsync(
            _officeOwnerId, AuditActions.ListingStatusChangedByAgencyOwner, "10.0.0.1",
            It.Is<string>(s => s.Contains("Available")), It.Is<string>(s => s.Contains("Sold")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task The_office_owner_loses_control_once_the_agent_left_the_office()
    {
        var (sut, property, _) = Office(agentStillMember: false);

        await Assert.ThrowsAsync<ForbiddenException>(
            () => sut.Handle(new ChangePropertyStatusCommand(property.Id, _officeOwnerId, PropertyStatus.Sold), CancellationToken.None));

        _sender.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Another_user_cannot_change_the_status()
    {
        var (sut, property, _) = Office();

        await Assert.ThrowsAsync<ForbiddenException>(
            () => sut.Handle(new ChangePropertyStatusCommand(property.Id, Guid.NewGuid(), PropertyStatus.Sold), CancellationToken.None));

        _sender.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task A_listing_without_an_office_is_the_publishers_alone()
    {
        var property = Property.Create("شقة", "وصف", _agentId, ListingType.ForRent, isPublished: true);
        _properties.Setup(x => x.GetByIdAsync(property.Id, It.IsAny<CancellationToken>())).ReturnsAsync(property);
        var sut = new ChangePropertyStatusCommandHandler(_properties.Object, _agencies.Object, _sender.Object, _audit.Object);

        await Assert.ThrowsAsync<ForbiddenException>(
            () => sut.Handle(new ChangePropertyStatusCommand(property.Id, _officeOwnerId, PropertyStatus.Rented), CancellationToken.None));
    }

    [Fact]
    public async Task A_missing_listing_is_not_found()
    {
        var sut = new ChangePropertyStatusCommandHandler(_properties.Object, _agencies.Object, _sender.Object, _audit.Object);

        await Assert.ThrowsAsync<NotFoundException>(
            () => sut.Handle(new ChangePropertyStatusCommand(Guid.NewGuid(), _agentId, PropertyStatus.Sold), CancellationToken.None));
    }
}
