using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using HudhudNestApi.Application.Admin.Services;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.ExtraListing;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Application.Plans.Interfaces;
using HudhudNestApi.Application.Plans.Services;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Listings.Enums;
using HudhudNestApi.Domain.Plans.Entities;
using HudhudNestApi.Domain.Users.Entities;

namespace HudhudNestApi.Application.Tests.Listings;

/// <summary>
/// The paid "one more listing" permission: a free-plan owner at the limit records a request, an administrator confirms the money
/// arrived, and only then may one more listing be created. The tests pin down who may buy, that a request grants nothing by
/// itself, and that one payment can never become two permissions.
/// </summary>
public sealed class ExtraListingTests
{
    private static readonly Guid AdminId = Guid.NewGuid();

    // ── Domain ───────────────────────────────────────────────────

    [Fact]
    public void Create_StartsPending_AndGrantsNothing()
    {
        var request = ExtraListingRequest.Create(Guid.NewGuid(), 1m, DateTime.UtcNow);

        Assert.Equal(ExtraListingRequestStatus.Pending, request.Status);
        Assert.Null(request.UsedForPropertyId);
        Assert.Equal(1m, request.AmountUsd);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Create_WithNonPositiveFee_Throws(int amount)
        => Assert.Throws<DomainException>(() => ExtraListingRequest.Create(Guid.NewGuid(), amount, DateTime.UtcNow));

    [Fact]
    public void Create_WithoutUser_Throws()
        => Assert.Throws<DomainException>(() => ExtraListingRequest.Create(Guid.Empty, 1m, DateTime.UtcNow));

    [Fact]
    public void Approve_ThenApproveAgain_Throws_SoOnePaymentIsOnePermission()
    {
        var request = ExtraListingRequest.Create(Guid.NewGuid(), 1m, DateTime.UtcNow);
        request.Approve(AdminId, "ref 123", DateTime.UtcNow);

        Assert.Equal(ExtraListingRequestStatus.Approved, request.Status);
        Assert.Throws<DomainException>(() => request.Approve(AdminId, null, DateTime.UtcNow));
        Assert.Throws<DomainException>(() => request.Reject(AdminId, null, DateTime.UtcNow));
    }

    [Fact]
    public void MarkUsed_OnlyAfterApproval_AndOnlyOnce()
    {
        var request = ExtraListingRequest.Create(Guid.NewGuid(), 1m, DateTime.UtcNow);
        var propertyId = Guid.NewGuid();

        Assert.Throws<DomainException>(() => request.MarkUsed(propertyId, DateTime.UtcNow));

        request.Approve(AdminId, null, DateTime.UtcNow);
        request.MarkUsed(propertyId, DateTime.UtcNow);

        Assert.Equal(ExtraListingRequestStatus.Used, request.Status);
        Assert.Equal(propertyId, request.UsedForPropertyId);
        Assert.Throws<DomainException>(() => request.MarkUsed(Guid.NewGuid(), DateTime.UtcNow));
    }

    [Fact]
    public void Reject_StoresTrimmedReason_AndCannotBeUsed()
    {
        var request = ExtraListingRequest.Create(Guid.NewGuid(), 1m, DateTime.UtcNow);
        request.Reject(AdminId, "  no payment  ", DateTime.UtcNow);

        Assert.Equal("no payment", request.ResolutionNote);
        Assert.Throws<DomainException>(() => request.MarkUsed(Guid.NewGuid(), DateTime.UtcNow));
    }

    [Fact]
    public void FeeIsOneDollar()
        => Assert.Equal(1.00m, ListingLifecyclePolicy.ExtraListingFeeUsd);

    // ── Request service ──────────────────────────────────────────

    [Fact]
    public async Task Request_FreeOwnerAtLimit_RecordsPendingRequest()
    {
        var f = new Fixture(active: 1, limit: 1);

        var quote = await f.Service.RequestAsync(f.UserId);

        Assert.False(quote.IsExistingPendingRequest);
        Assert.Equal(1.00m, quote.AmountUsd);
        f.Requests.Verify(r => r.AddAsync(
            It.Is<ExtraListingRequest>(x => x.UserId == f.UserId && x.Status == ExtraListingRequestStatus.Pending),
            It.IsAny<CancellationToken>()), Times.Once);
        f.Uow.Verify(u => u.CommitTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Request_WhenOneIsAlreadyPending_ReturnsIt_WithoutAddingAnother()
    {
        var f = new Fixture(active: 1, limit: 1);
        var pending = ExtraListingRequest.Create(f.UserId, 1m, DateTime.UtcNow);
        f.Requests.Setup(r => r.GetPendingByUserAsync(f.UserId, It.IsAny<CancellationToken>())).ReturnsAsync(pending);

        var quote = await f.Service.RequestAsync(f.UserId);

        Assert.True(quote.IsExistingPendingRequest);
        Assert.Equal(pending.Id, quote.RequestId);
        f.Requests.Verify(r => r.AddAsync(It.IsAny<ExtraListingRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Request_WhenRoomRemains_IsRefused()
    {
        var f = new Fixture(active: 0, limit: 1);

        var ex = await Assert.ThrowsAsync<ConflictException>(() => f.Service.RequestAsync(f.UserId));

        Assert.Equal(ExtraListingCodes.HasRoom, ex.Code);
        f.Uow.Verify(u => u.RollbackTransactionAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Request_WhenAnApprovedPermissionIsUnspent_IsRefused_SoNobodyPaysTwiceForOneListing()
    {
        var f = new Fixture(active: 1, limit: 1);
        f.Requests.Setup(r => r.CountApprovedAsync(f.UserId, It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var ex = await Assert.ThrowsAsync<ConflictException>(() => f.Service.RequestAsync(f.UserId));

        Assert.Equal(ExtraListingCodes.HasRoom, ex.Code);
    }

    [Fact]
    public async Task Request_OfficeMember_IsRefused()
    {
        var f = new Fixture(active: 1, limit: 1);
        f.Account.JoinAgency(Guid.NewGuid(), DateTime.UtcNow);

        var ex = await Assert.ThrowsAsync<ConflictException>(() => f.Service.RequestAsync(f.UserId));

        Assert.Equal(ExtraListingCodes.OfficeMember, ex.Code);
    }

    [Fact]
    public async Task Request_OwnerWithoutPlan_IsRefused()
    {
        var f = new Fixture(active: 1, limit: 1, selectPlan: false);

        var ex = await Assert.ThrowsAsync<ConflictException>(() => f.Service.RequestAsync(f.UserId));

        Assert.Equal(ExtraListingCodes.NoPlan, ex.Code);
    }

    [Fact]
    public async Task Request_OwnerOnPaidPlan_IsRefused()
    {
        var f = new Fixture(active: 1, limit: 1, tier: "premium");

        var ex = await Assert.ThrowsAsync<ConflictException>(() => f.Service.RequestAsync(f.UserId));

        Assert.Equal(ExtraListingCodes.PaidPlan, ex.Code);
    }

    [Fact]
    public async Task Status_ReportsWhetherOwnerCanBuy_AndPrice()
    {
        var f = new Fixture(active: 1, limit: 1);

        var status = await f.Service.GetStatusAsync(f.UserId);

        Assert.True(status.CanRequest);
        Assert.Null(status.BlockedCode);
        Assert.Equal(1.00m, status.PriceUsd);
        Assert.Equal(1, status.ActiveListings);
    }

    [Fact]
    public async Task Status_WithPendingRequest_CannotRequestAgain()
    {
        var f = new Fixture(active: 1, limit: 1);
        var pending = ExtraListingRequest.Create(f.UserId, 1m, DateTime.UtcNow);
        f.Requests.Setup(r => r.GetPendingByUserAsync(f.UserId, It.IsAny<CancellationToken>())).ReturnsAsync(pending);

        var status = await f.Service.GetStatusAsync(f.UserId);

        Assert.False(status.CanRequest);
        Assert.True(status.HasPendingRequest);
        Assert.Equal(pending.Id, status.PendingRequestId);
    }

    [Fact]
    public async Task Status_WithApprovedCredit_ReportsCredit_AndCannotRequest()
    {
        var f = new Fixture(active: 1, limit: 1);
        f.Requests.Setup(r => r.CountApprovedAsync(f.UserId, It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var status = await f.Service.GetStatusAsync(f.UserId);

        Assert.Equal(1, status.AvailableCredits);
        Assert.False(status.CanRequest);
    }

    // ── Admin decision ───────────────────────────────────────────

    [Fact]
    public async Task AdminApprove_ApprovesPendingRequest_AuditLogs_AndNotifies()
    {
        var request = ExtraListingRequest.Create(Guid.NewGuid(), 1m, DateTime.UtcNow);
        var (service, audit, notifications) = BuildAdmin(request);

        var result = await service.ApproveAsync(request.Id, "paid", AdminId, "1.2.3.4");

        Assert.True(result.Succeeded);
        Assert.Equal(ExtraListingRequestStatus.Approved, request.Status);
        audit.Verify(a => a.LogAsync(AdminId, AuditActions.ExtraListingRequestApprovedByAdmin, "1.2.3.4",
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
        notifications.Verify(n => n.NotifyBillingAsync(It.IsAny<Guid>(), It.IsAny<HudhudNestApi.Domain.Notifications.Enums.NotificationType>(), It.IsAny<HudhudNestApi.Application.Notifications.Localization.NotificationText>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AdminApprove_Twice_SecondIsConflict_AndDoesNotNotifyAgain()
    {
        var request = ExtraListingRequest.Create(Guid.NewGuid(), 1m, DateTime.UtcNow);
        var (service, _, notifications) = BuildAdmin(request);

        await service.ApproveAsync(request.Id, null, AdminId, null);
        var second = await service.ApproveAsync(request.Id, null, AdminId, null);

        Assert.True(second.Conflict);
        notifications.Verify(n => n.NotifyBillingAsync(It.IsAny<Guid>(), It.IsAny<HudhudNestApi.Domain.Notifications.Enums.NotificationType>(), It.IsAny<HudhudNestApi.Application.Notifications.Localization.NotificationText>(), It.IsAny<Guid?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AdminReject_RejectsPendingRequest_AndGrantsNothing()
    {
        var request = ExtraListingRequest.Create(Guid.NewGuid(), 1m, DateTime.UtcNow);
        var (service, audit, _) = BuildAdmin(request);

        var result = await service.RejectAsync(request.Id, "no payment received", AdminId, null);

        Assert.True(result.Succeeded);
        Assert.Equal(ExtraListingRequestStatus.Rejected, request.Status);
        audit.Verify(a => a.LogAsync(AdminId, AuditActions.ExtraListingRequestRejectedByAdmin, null,
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AdminDecision_OnUnknownRequest_IsNotFound()
    {
        var (service, _, _) = BuildAdmin(null);

        var result = await service.ApproveAsync(Guid.NewGuid(), null, AdminId, null);

        Assert.True(result.NotFound);
    }

    // ── Helpers ──────────────────────────────────────────────────

    private static (AdminExtraListingService Service, Mock<IAuditLogService> Audit, Mock<INotificationService> Notifications)
        BuildAdmin(ExtraListingRequest? request)
    {
        var requests = new Mock<IExtraListingRequestRepository>();
        requests.Setup(r => r.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => request is not null && request.Id == id ? request : null);

        var audit = new Mock<IAuditLogService>();
        var notifications = new Mock<INotificationService>();
        var service = new AdminExtraListingService(
            requests.Object,
            Mock.Of<IUnitOfWork>(),
            audit.Object,
            new BillingNotifier(notifications.Object, NullLogger<BillingNotifier>.Instance),
            NullLogger<AdminExtraListingService>.Instance);
        return (service, audit, notifications);
    }

    private sealed class Fixture
    {
        public Guid UserId { get; } = Guid.NewGuid();
        public UserAccount Account { get; }
        public Mock<IExtraListingRequestRepository> Requests { get; } = new();
        public Mock<IUnitOfWork> Uow { get; } = new();
        public ExtraListingService Service { get; }

        public Fixture(int active, int limit, string tier = "free", bool selectPlan = true)
        {
            Account = UserAccount.Create(UserId, "Naeem", "User", DateTime.UtcNow);
            var plan = Plan.Create(
                tier: tier, nameKey: "N", taglineKey: "T", priceKind: "monthly", priceUsd: tier == "free" ? 0m : 99m,
                featureKeys: new[] { "F" }, ctaKey: "C", isRecommended: false, displayOrder: 1, listingLimit: limit);
            if (selectPlan) Account.SelectPlan(plan.Id, DateTime.UtcNow);

            var agencies = new Mock<IAgencyRepository>();
            agencies.Setup(a => a.GetUserAccountAsync(UserId, It.IsAny<CancellationToken>())).ReturnsAsync(Account);

            var plans = new Mock<IPlanRepository>();
            plans.Setup(p => p.GetByIdAsync(plan.Id, It.IsAny<CancellationToken>())).ReturnsAsync(plan);

            var policy = new Mock<IListingQuotaPolicy>();
            policy.Setup(p => p.GetActiveListingLimitAsync(It.IsAny<UserAccount>(), It.IsAny<CancellationToken>())).ReturnsAsync(limit);

            var counter = new Mock<IActiveListingCounter>();
            counter.Setup(c => c.CountActiveListingsByOwnerAsync(UserId, It.IsAny<CancellationToken>())).ReturnsAsync(active);

            Service = new ExtraListingService(
                agencies.Object, plans.Object, policy.Object, counter.Object, Requests.Object, Uow.Object,
                NullLogger<ExtraListingService>.Instance);
        }
    }
}
