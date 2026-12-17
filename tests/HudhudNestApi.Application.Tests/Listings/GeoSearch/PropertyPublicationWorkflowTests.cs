using MediatR;
using Moq;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Commands.PublishProperty;
using HudhudNestApi.Application.Listings.Events;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Application.Listings.Queries.GetPropertyForManagement;
using HudhudNestApi.Application.Listings.Queries.GetMyProperties;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Domain.Listings.Entities;

namespace HudhudNestApi.Application.Tests.Listings;

public sealed class PropertyPublicationWorkflowTests
{
    [Fact]
    public void NewProperties_ArePublishedByDefault()
    {
        var property = Property.Create(
            "Published property",
            "Published property description",
            Guid.NewGuid(),
            ListingType.ForRent);

        Assert.True(property.IsPublished);
        Assert.NotNull(property.PublishedAt);
    }

    private static HudhudNestApi.Application.Listings.Views.IListingViewRepository NoViews()
    {
        var views = new Mock<HudhudNestApi.Application.Listings.Views.IListingViewRepository>();
        views.Setup(v => v.GetCountsAsync(It.IsAny<HudhudNestApi.Domain.Listings.Enums.ListingKind>(), It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, long>());
        return views.Object;
    }

    [Fact]
    public async Task MyProperties_ReturnsDraftsOwnedByCurrentUser()
    {
        var property = CreateProperty();
        var repository = RepositoryReturning(property);
        repository
            .Setup(x => x.GetByOwnerAsync(property.OwnerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([property]);
        var handler = new GetMyPropertiesQueryHandler(repository.Object, NoViews(), new HudhudNestApi.Application.Common.Images.PassThroughImageDeliveryService());

        var result = await handler.Handle(
            new GetMyPropertiesQuery(property.OwnerId),
            CancellationToken.None);

        var item = Assert.Single(result);
        Assert.Equal(property.Id, item.Id);
        Assert.False(item.IsPublished);
    }

    [Fact]
    public async Task Owner_CanPreviewOwnUnpublishedProperty()
    {
        var property = CreateProperty();
        var repository = RepositoryReturning(property);
        var handler = new GetPropertyForManagementQueryHandler(repository.Object, NoViews(), new HudhudNestApi.Application.Common.Images.PassThroughImageDeliveryService());

        var result = await handler.Handle(
            new GetPropertyForManagementQuery(property.Id, property.OwnerId, IsAdmin: false),
            CancellationToken.None);

        Assert.Equal(property.Id, result.Id);
        Assert.False(result.IsPublished);
    }

    [Fact]
    public async Task AnotherUser_CannotPreviewUnpublishedProperty()
    {
        var property = CreateProperty();
        var repository = RepositoryReturning(property);
        var handler = new GetPropertyForManagementQueryHandler(repository.Object, NoViews(), new HudhudNestApi.Application.Common.Images.PassThroughImageDeliveryService());

        await Assert.ThrowsAsync<ForbiddenException>(() => handler.Handle(
            new GetPropertyForManagementQuery(property.Id, Guid.NewGuid(), IsAdmin: false),
            CancellationToken.None));
    }

    [Fact]
    public async Task PublishingCompleteProperty_MakesItPublicAndSetsDates()
    {
        var property = CreateProperty();
        property.ExpiresAt = DateTime.UtcNow.AddDays(-1);
        property.Images.Add(new PropertyImage
        {
            PropertyId = property.Id,
            Url = "https://cdn.example/property.jpg",
            PublicId = "property"
        });

        var repository = RepositoryReturning(property);
        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork
            .Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);
        var publisher = new Mock<IPublisher>();
        var handler = new PublishPropertyCommandHandler(repository.Object, unitOfWork.Object, publisher.Object);

        await handler.Handle(
            new PublishPropertyCommand(property.Id, property.OwnerId, IsAdmin: false),
            CancellationToken.None);

        Assert.True(property.IsPublished);
        Assert.NotNull(property.PublishedAt);
        Assert.True(
            property.ExpiresAt > DateTime.UtcNow.Add(ListingLifecyclePolicy.PublicationPeriod).AddMinutes(-10));
        unitOfWork.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);

        // Phase 4: publishing a property must raise PropertyPublishedEvent so SocialDistribution
        // can react — Listings itself never references SocialDistribution, only MediatR.
        publisher.Verify(x => x.Publish(
            It.Is<PropertyPublishedEvent>(e => e.PropertyId == property.Id && e.PublishedByUserId == property.OwnerId),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PublishingAlreadyPublishedProperty_DoesNotRaiseEventAgain()
    {
        var property = CreateProperty();
        property.Publish(); // already published
        var repository = RepositoryReturning(property);
        var unitOfWork = new Mock<IUnitOfWork>();
        var publisher = new Mock<IPublisher>();
        var handler = new PublishPropertyCommandHandler(repository.Object, unitOfWork.Object, publisher.Object);

        await handler.Handle(
            new PublishPropertyCommand(property.Id, property.OwnerId, IsAdmin: false),
            CancellationToken.None);

        // The handler's own early-return guard ("already published") means Publish() is never
        // called a second time and the event never fires again — this is the natural
        // idempotency PropertyPublishedDistributionHandler's remarks rely on.
        publisher.Verify(x => x.Publish(It.IsAny<PropertyPublishedEvent>(), It.IsAny<CancellationToken>()), Times.Never);
        unitOfWork.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task PublishingWithoutImages_IsRejected()
    {
        var property = CreateProperty();
        var repository = RepositoryReturning(property);
        var handler = new PublishPropertyCommandHandler(
            repository.Object,
            Mock.Of<IUnitOfWork>(),
            Mock.Of<IPublisher>());

        var exception = await Assert.ThrowsAsync<ValidationException>(() => handler.Handle(
            new PublishPropertyCommand(property.Id, property.OwnerId, IsAdmin: false),
            CancellationToken.None));

        Assert.Contains("Images", exception.Errors.Keys);
        Assert.False(property.IsPublished);
    }

    [Fact]
    public async Task AnotherUser_CannotPublishProperty()
    {
        var property = CreateProperty();
        property.Images.Add(new PropertyImage
        {
            PropertyId = property.Id,
            Url = "https://cdn.example/property.jpg",
            PublicId = "property"
        });
        var repository = RepositoryReturning(property);
        var handler = new PublishPropertyCommandHandler(
            repository.Object,
            Mock.Of<IUnitOfWork>(),
            Mock.Of<IPublisher>());

        await Assert.ThrowsAsync<ForbiddenException>(() => handler.Handle(
            new PublishPropertyCommand(property.Id, Guid.NewGuid(), IsAdmin: false),
            CancellationToken.None));
    }

    // QA Phase 8 (P8-D06a): hide without deleting.
    [Fact]
    public async Task Owner_CanHideAPublishedListing_AndItKeepsItsExpiry()
    {
        var property = CreateProperty();
        property.Publish();
        var expiry = DateTime.UtcNow.AddDays(40);
        property.ExpiresAt = expiry;
        var repository = RepositoryReturning(property);
        var unitOfWork = new Mock<IUnitOfWork>();
        var handler = new HudhudNestApi.Application.Listings.Commands.UnpublishProperty.UnpublishPropertyCommandHandler(
            repository.Object, unitOfWork.Object);

        await handler.Handle(
            new HudhudNestApi.Application.Listings.Commands.UnpublishProperty.UnpublishPropertyCommand(
                property.Id, property.OwnerId, IsAdmin: false),
            CancellationToken.None);

        Assert.False(property.IsPublished);
        Assert.False(property.IsDeleted);
        Assert.Equal(expiry, property.ExpiresAt);
        unitOfWork.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AnotherUser_CannotHideSomeoneElsesListing()
    {
        var property = CreateProperty();
        property.Publish();
        var handler = new HudhudNestApi.Application.Listings.Commands.UnpublishProperty.UnpublishPropertyCommandHandler(
            RepositoryReturning(property).Object, Mock.Of<IUnitOfWork>());

        await Assert.ThrowsAsync<ForbiddenException>(() => handler.Handle(
            new HudhudNestApi.Application.Listings.Commands.UnpublishProperty.UnpublishPropertyCommand(
                property.Id, Guid.NewGuid(), IsAdmin: false),
            CancellationToken.None));
        Assert.True(property.IsPublished);
    }

    [Fact]
    public async Task HidingAnAlreadyHiddenListing_IsANoOp()
    {
        var property = CreateProperty(); // created unpublished
        var unitOfWork = new Mock<IUnitOfWork>();
        var handler = new HudhudNestApi.Application.Listings.Commands.UnpublishProperty.UnpublishPropertyCommandHandler(
            RepositoryReturning(property).Object, unitOfWork.Object);

        await handler.Handle(
            new HudhudNestApi.Application.Listings.Commands.UnpublishProperty.UnpublishPropertyCommand(
                property.Id, property.OwnerId, IsAdmin: false),
            CancellationToken.None);

        unitOfWork.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    private static Property CreateProperty()
        => Property.Create(
            "Test property",
            "Complete property description",
            Guid.NewGuid(),
            ListingType.ForRent,
            "SY",
            "SYP",
            isPublished: false);

    private static Mock<IPropertyRepository> RepositoryReturning(Property property)
    {
        var repository = new Mock<IPropertyRepository>();
        repository
            .Setup(x => x.GetByIdWithDetailsAsync(property.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(property);
        return repository;
    }
}
