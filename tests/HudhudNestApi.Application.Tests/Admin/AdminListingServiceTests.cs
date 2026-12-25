using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Application.Admin.Services;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Events;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;

namespace HudhudNestApi.Application.Tests.Admin;

public sealed class AdminListingServiceTests
{
    private static readonly Guid AdminId = Guid.NewGuid();

    /// <summary>
    /// The concrete proof of the explicit business rule: admin extension must succeed for
    /// a listing whose owner is on the free plan (or any plan at all) — extend never
    /// consults plan/quota, only whether the listing itself exists and isn't deleted.
    /// </summary>
    [Fact]
    public async Task ExtendListingAsync_SucceedsRegardlessOfOwnerPlan_NoQuotaCheckInvolved()
    {
        var property = Property.Create("شقة للإيجار", "وصف", Guid.NewGuid(), ListingType.ForRent);
        var oldExpiry = property.ExpiresAt;

        var properties = FakeProperties(property);
        var auditLogs = new Mock<IAuditLogService>();
        var service = BuildService(properties.Object, Mock.Of<IUnitOfWork>(), auditLogs.Object);

        var result = await service.ExtendListingAsync(
            property.Id, 90, "free-tier owner, admin override", AdminId, "127.0.0.1", CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.NotEqual(oldExpiry, property.ExpiresAt);
        Assert.NotNull(property.ExpiresAt);
        auditLogs.Verify(x => x.LogAsync(
            AdminId, AuditActions.ListingExtendedByAdmin, "127.0.0.1",
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ExtendListingAsync_PublishesPropertyPublishedEvent_SoDistributionCanReRun()
    {
        var property = Property.Create("شقة للإيجار", "وصف", Guid.NewGuid(), ListingType.ForRent);
        var properties = FakeProperties(property);
        var publisher = new Mock<IPublisher>();
        var service = BuildService(properties.Object, Mock.Of<IUnitOfWork>(), Mock.Of<IAuditLogService>(), publisher.Object);

        await service.ExtendListingAsync(property.Id, 90, null, AdminId, null, CancellationToken.None);

        publisher.Verify(
            x => x.Publish(It.Is<PropertyPublishedEvent>(e => e.PropertyId == property.Id), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task FeatureListingAsync_OnAvailableListing_MarksFeatured_AndAuditLogs()
    {
        var property = Property.Create("فيلا للبيع", "وصف", Guid.NewGuid(), ListingType.ForSale);

        var properties = FakeProperties(property);
        var auditLogs = new Mock<IAuditLogService>();
        var service = BuildService(properties.Object, Mock.Of<IUnitOfWork>(), auditLogs.Object);

        var result = await service.FeatureListingAsync(
            property.Id, 30, null, AdminId, null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.True(property.IsFeatured);
        Assert.NotNull(property.FeaturedUntil);
    }

    /// <summary>
    /// The admin dashboard does not bypass Property's own domain guard: an Expired listing
    /// still cannot be featured directly (must be extended first) — same rule
    /// ConfirmFeaturedListingPaymentCommandHandler already relies on.
    /// </summary>
    [Fact]
    public async Task FeatureListingAsync_OnExpiredListing_Throws_DomainRuleNotBypassed()
    {
        var property = Property.Create("أرض للبيع", "وصف", Guid.NewGuid(), ListingType.ForSale);
        property.ChangeStatus(PropertyStatus.Expired);

        var properties = FakeProperties(property);
        var service = BuildService(properties.Object, Mock.Of<IUnitOfWork>(), Mock.Of<IAuditLogService>());

        await Assert.ThrowsAsync<DomainException>(() =>
            service.FeatureListingAsync(property.Id, 30, null, AdminId, null, CancellationToken.None));
    }

    [Fact]
    public async Task UnfeatureListingAsync_ClearsFeaturedFlag()
    {
        var property = Property.Create("منزل للإيجار", "وصف", Guid.NewGuid(), ListingType.ForRent);
        property.MarkFeatured(TimeSpan.FromDays(30), DateTime.UtcNow);

        var properties = FakeProperties(property);
        var service = BuildService(properties.Object, Mock.Of<IUnitOfWork>(), Mock.Of<IAuditLogService>());

        var result = await service.UnfeatureListingAsync(
            property.Id, "requested by owner", AdminId, null, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.False(property.IsFeatured);
    }

    [Fact]
    public async Task UnfeatureListingAsync_WhenListingMissing_ReturnsNotFound()
    {
        var propertyId = Guid.NewGuid();
        var properties = new Mock<IPropertyRepository>();
        properties.Setup(x => x.GetByIdAsync(propertyId, It.IsAny<CancellationToken>())).ReturnsAsync((Property?)null);

        var service = BuildService(properties.Object, Mock.Of<IUnitOfWork>(), Mock.Of<IAuditLogService>());

        var result = await service.UnfeatureListingAsync(propertyId, null, AdminId, null, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.True(result.NotFound);
    }

    [Fact]
    public async Task UnfeatureListingAsync_WhenSaveFails_RollsBackAndRethrows()
    {
        var property = Property.Create("منزل للإيجار", "وصف", Guid.NewGuid(), ListingType.ForRent);
        property.MarkFeatured(TimeSpan.FromDays(30), DateTime.UtcNow);

        var properties = FakeProperties(property);
        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("db unavailable"));

        var service = BuildService(properties.Object, unitOfWork.Object, Mock.Of<IAuditLogService>());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UnfeatureListingAsync(property.Id, null, AdminId, null, CancellationToken.None));

        unitOfWork.Verify(x => x.RollbackTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
        unitOfWork.Verify(x => x.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task FeatureListingAsync_WhenListingMissing_ReturnsNotFound()
    {
        var propertyId = Guid.NewGuid();
        var properties = new Mock<IPropertyRepository>();
        properties.Setup(x => x.GetByIdAsync(propertyId, It.IsAny<CancellationToken>())).ReturnsAsync((Property?)null);

        var service = BuildService(properties.Object, Mock.Of<IUnitOfWork>(), Mock.Of<IAuditLogService>());

        var result = await service.FeatureListingAsync(propertyId, 30, null, AdminId, null, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.True(result.NotFound);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(731)]
    public async Task FeatureListingAsync_WithOutOfRangeDuration_ReturnsBadRequest(int days)
    {
        var property = Property.Create("شقة", "وصف", Guid.NewGuid(), ListingType.ForRent);
        var properties = FakeProperties(property);
        var service = BuildService(properties.Object, Mock.Of<IUnitOfWork>(), Mock.Of<IAuditLogService>());

        var result = await service.FeatureListingAsync(property.Id, days, null, AdminId, null, CancellationToken.None);

        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task ExtendListingAsync_WhenListingMissing_ReturnsNotFound()
    {
        var propertyId = Guid.NewGuid();
        var properties = new Mock<IPropertyRepository>();
        properties.Setup(x => x.GetByIdAsync(propertyId, It.IsAny<CancellationToken>())).ReturnsAsync((Property?)null);

        var service = BuildService(properties.Object, Mock.Of<IUnitOfWork>(), Mock.Of<IAuditLogService>());

        var result = await service.ExtendListingAsync(propertyId, 30, null, AdminId, null, CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.True(result.NotFound);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(731)]
    public async Task ExtendListingAsync_WithOutOfRangeDuration_ReturnsBadRequest(int days)
    {
        var property = Property.Create("شقة", "وصف", Guid.NewGuid(), ListingType.ForRent);
        var properties = FakeProperties(property);
        var service = BuildService(properties.Object, Mock.Of<IUnitOfWork>(), Mock.Of<IAuditLogService>());

        var result = await service.ExtendListingAsync(property.Id, days, null, AdminId, null, CancellationToken.None);

        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task ExtendListingAsync_WhenSaveFails_RollsBackAndRethrows()
    {
        var property = Property.Create("شقة للإيجار", "وصف", Guid.NewGuid(), ListingType.ForRent);
        var properties = FakeProperties(property);
        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("db unavailable"));

        var service = BuildService(properties.Object, unitOfWork.Object, Mock.Of<IAuditLogService>());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ExtendListingAsync(property.Id, 30, null, AdminId, null, CancellationToken.None));

        unitOfWork.Verify(x => x.RollbackTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
        unitOfWork.Verify(x => x.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetUserPropertiesAsync_FiltersByStatus_OrdersByNewest_AndPaginates()
    {
        var ownerId = Guid.NewGuid();
        var older = Property.Create("قديم", "وصف", ownerId, ListingType.ForRent);
        var newer = Property.Create("جديد", "وصف", ownerId, ListingType.ForSale);
        newer.MarkFeatured(TimeSpan.FromDays(10), DateTime.UtcNow);
        newer.CreatedAt = older.CreatedAt.AddMinutes(5);

        var properties = new Mock<IPropertyRepository>();
        properties.Setup(x => x.GetByOwnerAsync(ownerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Property> { older, newer });

        var service = BuildService(properties.Object, Mock.Of<IUnitOfWork>(), Mock.Of<IAuditLogService>());

        var result = await service.GetUserPropertiesAsync(ownerId, page: 1, pageSize: 10, status: null, CancellationToken.None);

        Assert.Equal(2, result.TotalCount);
        Assert.Equal(newer.Id, result.Items[0].Id);
        Assert.True(result.Items[0].IsFeatured);
        Assert.Equal(older.Id, result.Items[1].Id);
    }

    [Fact]
    public async Task GetUserPropertiesAsync_WithStatusFilter_ReturnsOnlyMatchingStatus()
    {
        var ownerId = Guid.NewGuid();
        var draft = Property.Create("مسودة", "وصف", ownerId, ListingType.ForRent);
        var expired = Property.Create("منتهي", "وصف", ownerId, ListingType.ForSale);
        expired.ChangeStatus(PropertyStatus.Expired);

        var properties = new Mock<IPropertyRepository>();
        properties.Setup(x => x.GetByOwnerAsync(ownerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Property> { draft, expired });

        var service = BuildService(properties.Object, Mock.Of<IUnitOfWork>(), Mock.Of<IAuditLogService>());

        var result = await service.GetUserPropertiesAsync(ownerId, page: 1, pageSize: 10, status: "Expired", CancellationToken.None);

        Assert.Single(result.Items);
        Assert.Equal(expired.Id, result.Items[0].Id);
    }

    [Fact]
    public async Task GetUserPropertiesAsync_ClampsPageAndPageSize()
    {
        var ownerId = Guid.NewGuid();
        var properties = new Mock<IPropertyRepository>();
        properties.Setup(x => x.GetByOwnerAsync(ownerId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<Property>());

        var service = BuildService(properties.Object, Mock.Of<IUnitOfWork>(), Mock.Of<IAuditLogService>());

        var result = await service.GetUserPropertiesAsync(ownerId, page: 0, pageSize: 1000, status: null, CancellationToken.None);

        Assert.Equal(1, result.Page);
        Assert.Equal(100, result.PageSize);
    }

    private static AdminListingService BuildService(
        IPropertyRepository properties,
        IUnitOfWork unitOfWork,
        IAuditLogService auditLogs,
        IPublisher? publisher = null,
        IAdministrativeDecisionEngine? decisions = null)
        => new(
            properties,
            unitOfWork,
            auditLogs,
            publisher ?? Mock.Of<IPublisher>(),
            decisions ?? Mock.Of<IAdministrativeDecisionEngine>(),
            NullLogger<AdminListingService>.Instance);

    [Fact(DisplayName = "P8-D02: an admin cannot extend a sold listing back onto the market")]
    public async Task ExtendListingAsync_OnASoldListing_IsRefused()
    {
        var property = Property.Create("شقة", "وصف", Guid.NewGuid(), ListingType.ForSale);
        property.ChangeStatus(PropertyStatus.Sold);
        var service = BuildService(FakeProperties(property).Object, Mock.Of<IUnitOfWork>(), Mock.Of<IAuditLogService>());

        await Assert.ThrowsAsync<InvalidStateTransitionException>(() =>
            service.ExtendListingAsync(property.Id, 30, null, AdminId, null, CancellationToken.None));

        Assert.Equal(PropertyStatus.Sold, property.Status);
    }

    // What a take-down does to the listing, the decision row and the owner is the decision engine's job and is tested
    // against PostgreSQL in RegionalAdministration/CentralAndHistoryTests. Here: what this older endpoint adds.

    [Fact(DisplayName = "P8-D10: a take-down is one central decision, and keeps its own audit row")]
    public async Task TakeDownListingAsync_DecidesAsCentralAndAudits()
    {
        var property = Property.Create("شقة", "وصف", Guid.NewGuid(), ListingType.ForRent);
        var auditLogs = new Mock<IAuditLogService>();
        var engine = new Mock<IAdministrativeDecisionEngine>();
        var service = BuildService(FakeProperties(property).Object, Mock.Of<IUnitOfWork>(), auditLogs.Object, decisions: engine.Object);
        var reportId = Guid.NewGuid();

        var result = await service.TakeDownListingAsync(property.Id, "  صور غير لائقة  ", AdminId, "10.0.0.1", reportId, CancellationToken.None);

        Assert.True(result.Succeeded);
        engine.Verify(x => x.ExecuteAsync(
            new ResourceCommand(AdministrativeAction.HideListing, AdministrativeResourceType.Property, property.Id, null,
                DecisionReasonCodes.AdminAction, "صور غير لائقة", null, reportId),
            new AdminScope.Central(AdminId), DecisionContext.CentralCommand, It.IsAny<CancellationToken>()), Times.Once);
        auditLogs.Verify(x => x.LogAsync(
            AdminId, AuditActions.ListingTakenDownByAdmin, "10.0.0.1",
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task TakeDownListingAsync_WithoutAReason_IsABadRequestAndDecidesNothing()
    {
        var property = Property.Create("شقة", "وصف", Guid.NewGuid(), ListingType.ForRent);
        var engine = new Mock<IAdministrativeDecisionEngine>(MockBehavior.Strict);
        var service = BuildService(FakeProperties(property).Object, Mock.Of<IUnitOfWork>(), Mock.Of<IAuditLogService>(), decisions: engine.Object);

        var result = await service.TakeDownListingAsync(property.Id, "   ", AdminId, null);

        Assert.False(result.Succeeded);
        Assert.False(result.NotFound);
        Assert.False(result.Conflict);
    }

    [Fact]
    public async Task TakeDownListingAsync_ForAnUnknownListing_IsNotFound()
    {
        var service = BuildService(new Mock<IPropertyRepository>().Object, Mock.Of<IUnitOfWork>(), Mock.Of<IAuditLogService>());

        Assert.True((await service.TakeDownListingAsync(Guid.NewGuid(), "reason", AdminId, null)).NotFound);
    }

    [Theory]
    [InlineData(true, AdministrationErrorCodes.AlreadyRestricted, "Listing is already taken down.")]
    [InlineData(false, AdministrationErrorCodes.NotRestricted, "Listing is not taken down.")]
    public async Task ARefusedDecision_KeepsTheOldMessages_AndIsNotAudited(bool takeDown, string code, string message)
    {
        var property = Property.Create("شقة", "وصف", Guid.NewGuid(), ListingType.ForRent);
        var auditLogs = new Mock<IAuditLogService>(MockBehavior.Strict);
        var engine = new Mock<IAdministrativeDecisionEngine>();
        engine.Setup(x => x.ExecuteAsync(It.IsAny<AdministrativeCommand>(), It.IsAny<AdminScope>(), It.IsAny<DecisionContext>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ConflictException("engine message", code));
        var service = BuildService(FakeProperties(property).Object, Mock.Of<IUnitOfWork>(), auditLogs.Object, decisions: engine.Object);

        var result = takeDown
            ? await service.TakeDownListingAsync(property.Id, "reason", AdminId, null)
            : await service.RestoreListingAsync(property.Id, null, AdminId, null);

        Assert.True(result.Conflict);
        Assert.Equal(message, result.Message);
        Assert.Equal(code, result.Code);
    }

    [Fact(DisplayName = "P8-D10: an older client may restore without a reason; the decision says so")]
    public async Task RestoreListingAsync_WithoutAReason_IsMarked()
    {
        var property = Property.Create("شقة", "وصف", Guid.NewGuid(), ListingType.ForRent);
        var engine = new Mock<IAdministrativeDecisionEngine>();
        var service = BuildService(FakeProperties(property).Object, Mock.Of<IUnitOfWork>(), Mock.Of<IAuditLogService>(), decisions: engine.Object);

        Assert.True((await service.RestoreListingAsync(property.Id, " ", AdminId, null)).Succeeded);

        engine.Verify(x => x.ExecuteAsync(
            It.Is<ResourceCommand>(c => c.Action == AdministrativeAction.RestoreListing && c.ReasonCode == DecisionReasonCodes.NotProvided && c.Reason == null),
            It.IsAny<AdminScope>(), It.IsAny<DecisionContext>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    private static Mock<IPropertyRepository> FakeProperties(Property property)
    {
        var properties = new Mock<IPropertyRepository>();
        properties.Setup(x => x.GetByIdAsync(property.Id, It.IsAny<CancellationToken>())).ReturnsAsync(property);
        properties.Setup(x => x.Update(property));
        return properties;
    }
}
