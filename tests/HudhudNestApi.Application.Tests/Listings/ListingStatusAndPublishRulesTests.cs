using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Commands.UpdateProperty;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Users.Entities;

namespace HudhudNestApi.Application.Tests.Listings;

/// <summary>
/// Platform audit 2026-11-18:
/// HN-09: PUT with isPublished=true follows the same rule as PATCH /publish (photo required,
/// publication window started).
/// HN-10: an owner's edit may neither enter nor leave Expired (owner decision: only a paid
/// extension brings an expired listing back).
/// </summary>
public sealed class ListingStatusAndPublishRulesTests
{
    private readonly Guid _ownerId = Guid.NewGuid();
    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly Mock<IPropertyImageRepository> _images = new();

    private (UpdatePropertyCommandHandler Sut, Property Property) Build(PropertyStatus current, bool published = true)
    {
        var property = Property.Create("شقة للبيع", "وصف الشقة", _ownerId, ListingType.ForSale, isPublished: published);
        property.ChangeStatus(current);

        var ownership = new Mock<IPropertyOwnershipService>();
        ownership
            .Setup(x => x.GetOwnedPropertyOrThrowAsync(property.Id, _ownerId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(property);

        var agencies = new Mock<IAgencyRepository>();
        agencies
            .Setup(x => x.GetUserAccountAsync(_ownerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(UserAccount.Create(_ownerId, "Qa", "Owner", DateTime.UtcNow));

        var sut = new UpdatePropertyCommandHandler(
            Mock.Of<IPropertyRepository>(),
            ownership.Object,
            Mock.Of<IPropertyPriceHistoryRepository>(),
            _uow.Object,
            Mock.Of<INotificationService>(),
            Mock.Of<ILocationSuggestionService>(),
            Mock.Of<ILocationHierarchyChecker>(),
            Mock.Of<ICommonLookupService>(),
            Mock.Of<IPublisher>(),
            NullLogger<UpdatePropertyCommandHandler>.Instance,
            Mock.Of<IListingQuotaGuard>(),
            agencies.Object,
            images: _images.Object);

        return (sut, property);
    }

    private UpdatePropertyCommand Command(Property property, PropertyStatus? status = null, bool? isPublished = null)
        => System.Text.Json.JsonSerializer.Deserialize<UpdatePropertyCommand>("{}")! with
        {
            PropertyId = property.Id,
            RequestingUserId = _ownerId,
            Status = status,
            IsPublished = isPublished
        };

    [Theory]
    [InlineData(PropertyStatus.Available)]
    [InlineData(PropertyStatus.Reserved)]
    [InlineData(PropertyStatus.Sold)]
    [InlineData(PropertyStatus.Archived)]
    public async Task An_expired_listing_cannot_be_moved_by_an_edit(PropertyStatus target)
    {
        var (sut, property) = Build(PropertyStatus.Expired);

        var ex = await Assert.ThrowsAsync<InvalidStateTransitionException>(
            () => sut.Handle(Command(property, status: target), CancellationToken.None));

        Assert.Equal(Property.ExpiredExtendOnlyCode, ex.Code);
        Assert.Equal(PropertyStatus.Expired, property.Status);
        _uow.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(PropertyStatus.Available)]
    [InlineData(PropertyStatus.Archived)]
    public async Task An_owner_cannot_set_Expired_by_hand(PropertyStatus current)
    {
        var (sut, property) = Build(current);

        var ex = await Assert.ThrowsAsync<InvalidStateTransitionException>(
            () => sut.Handle(Command(property, status: PropertyStatus.Expired), CancellationToken.None));

        Assert.Equal(Property.ExpiredExtendOnlyCode, ex.Code);
        Assert.Equal(current, property.Status);
    }

    [Fact]
    public async Task Sending_the_same_Expired_status_back_is_not_a_move()
    {
        var (sut, property) = Build(PropertyStatus.Expired);

        await sut.Handle(Command(property, status: PropertyStatus.Expired), CancellationToken.None);

        Assert.Equal(PropertyStatus.Expired, property.Status);
    }

    [Fact]
    public async Task Publishing_through_an_edit_without_photos_is_refused_like_PATCH_publish()
    {
        var (sut, property) = Build(PropertyStatus.Available, published: false);
        _images.Setup(x => x.CountImagesAsync(property.Id, It.IsAny<CancellationToken>())).ReturnsAsync(0);

        var ex = await Assert.ThrowsAsync<ValidationException>(
            () => sut.Handle(Command(property, isPublished: true), CancellationToken.None));

        Assert.Contains("Images", ex.Errors.Keys);
        Assert.False(property.IsPublished);
    }

    [Fact]
    public async Task Publishing_through_an_edit_starts_a_publication_window_when_there_is_none()
    {
        var (sut, property) = Build(PropertyStatus.Available, published: false);
        property.ExpiresAt = null;
        _images.Setup(x => x.CountImagesAsync(property.Id, It.IsAny<CancellationToken>())).ReturnsAsync(2);
        var before = DateTime.UtcNow;

        await sut.Handle(Command(property, isPublished: true), CancellationToken.None);

        Assert.True(property.IsPublished);
        Assert.NotNull(property.ExpiresAt);
        Assert.InRange(
            property.ExpiresAt!.Value,
            before.Add(ListingLifecyclePolicy.PublicationPeriod),
            DateTime.UtcNow.Add(ListingLifecyclePolicy.PublicationPeriod));
    }

    [Fact]
    public async Task Publishing_through_an_edit_keeps_a_running_window()
    {
        var (sut, property) = Build(PropertyStatus.Available, published: false);
        var running = DateTime.UtcNow.AddDays(10);
        property.ExpiresAt = running;
        _images.Setup(x => x.CountImagesAsync(property.Id, It.IsAny<CancellationToken>())).ReturnsAsync(1);

        await sut.Handle(Command(property, isPublished: true), CancellationToken.None);

        Assert.Equal(running, property.ExpiresAt);
    }
}
