using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Notifications.DTOs;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Application.Notifications.Localization;
using HudhudNestApi.Application.ShortStay.Commands.CreateBooking;
using HudhudNestApi.Application.ShortStay.Interfaces;
using HudhudNestApi.Application.ShortStay.Services;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Domain.ShortStay.Entities;

namespace HudhudNestApi.Application.Tests.ShortStay.Commands;

public sealed class CreateBookingCommandHandlerTests
{
    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow.Date);

    private static (AccommodationUnit unit, ShortStayListing listing) CreatePublishedUnit(
        Guid ownerId, bool instantBooking = true, int capacity = 4, decimal basePrice = 100m)
    {
        var listing = ShortStayListing.Create(
            ownerId, 1, "Test Listing", "desc", capacity, 2, 1,
            new TimeOnly(14, 0), new TimeOnly(11, 0), 33.5m, 36.3m);
        listing.UpdateBookingSettings(instantBooking, !instantBooking);

        var roomType = new RoomType { Name = "Default", BasePricePerNight = basePrice, ShortStayListing = listing };
        var unit = new AccommodationUnit { Label = "Unit 1", RoomType = roomType };
        roomType.Units.Add(unit);
        listing.RoomTypes.Add(roomType);
        listing.UpdateLocation(33.5m, 36.3m, null, null, null, "دمشق", HudhudNestApi.Domain.ShortStay.Enums.LocationVisibility.Exact);
        listing.Publish();

        return (unit, listing);
    }

    private static CreateBookingCommandHandler MakeHandler(
        AccommodationUnit unit,
        bool hasOverlap = false,
        bool hasOpenBookingForGuest = false,
        IReadOnlyList<PricingRule>? pricingRules = null,
        IReadOnlyList<MinimumStayRule>? minimumStayRules = null)
    {
        return new CreateBookingCommandHandler(
            new StubUnitRepository(unit),
            new StubBookingRepository(hasOverlap, hasOpenBookingForGuest),
            new StubPricingRuleRepository(pricingRules ?? []),
            new StubMinimumStayRuleRepository(minimumStayRules ?? []),
            new PricingCalculationService(),
            new NoOpUnitOfWork(),
            new NoOpNotificationService(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<CreateBookingCommandHandler>.Instance);
    }

    [Fact]
    public async Task Handle_ValidInstantBooking_ReturnsConfirmedBooking()
    {
        var owner = Guid.NewGuid();
        var (unit, _) = CreatePublishedUnit(owner);
        var handler = MakeHandler(unit);

        var result = await handler.Handle(
            new CreateBookingCommand(unit.Id, Guid.NewGuid(), Today.AddDays(5), Today.AddDays(7),
                2, 0, 0, "PayOnArrival", true),
            CancellationToken.None);

        Assert.Equal("Confirmed", result.Status);
        Assert.Equal(200m, result.TotalAmount);
    }

    [Fact]
    public async Task Handle_Refuses_ASecondOpenRequestFromTheSameGuest_WithAStableCode()
    {
        // QA Phase 26, P26-D04a: a double tap or two tabs made identical requests and the host got one notice each.
        var (unit, _) = CreatePublishedUnit(Guid.NewGuid(), instantBooking: false);
        var handler = MakeHandler(unit, hasOpenBookingForGuest: true);

        var ex = await Assert.ThrowsAsync<ConflictException>(() => handler.Handle(
            new CreateBookingCommand(unit.Id, Guid.NewGuid(), Today.AddDays(5), Today.AddDays(7), 2, 0, 0, "PayOnArrival", true),
            CancellationToken.None));

        Assert.Equal("BOOKING_DUPLICATE_OPEN", ex.Code);
    }

    [Fact]
    public async Task Handle_Throws_WhenListingNotPublished()
    {
        var owner = Guid.NewGuid();
        var listing = ShortStayListing.Create(owner, 1, "T", "d", 4, 2, 1,
            new TimeOnly(14, 0), new TimeOnly(11, 0), 33.5m, 36.3m);
        listing.UpdateBookingSettings(true, false);
        var roomType = new RoomType { Name = "Default", BasePricePerNight = 100m, ShortStayListing = listing };
        var unit = new AccommodationUnit { Label = "Unit 1", RoomType = roomType };
        roomType.Units.Add(unit);
        listing.RoomTypes.Add(roomType);
        // deliberately NOT published

        var handler = MakeHandler(unit);

        await Assert.ThrowsAsync<DomainException>(() => handler.Handle(
            new CreateBookingCommand(unit.Id, Guid.NewGuid(), Today.AddDays(5), Today.AddDays(7),
                2, 0, 0, "PayOnArrival", true),
            CancellationToken.None));
    }

    [Fact]
    public async Task Handle_Throws_WhenOwnerBooksOwnListing()
    {
        var owner = Guid.NewGuid();
        var (unit, _) = CreatePublishedUnit(owner);
        var handler = MakeHandler(unit);

        await Assert.ThrowsAsync<DomainException>(() => handler.Handle(
            new CreateBookingCommand(unit.Id, owner, Today.AddDays(5), Today.AddDays(7),
                2, 0, 0, "PayOnArrival", true),
            CancellationToken.None));
    }

    [Fact]
    public async Task Handle_Throws_WhenGuestsExceedCapacity()
    {
        var owner = Guid.NewGuid();
        var (unit, _) = CreatePublishedUnit(owner, capacity: 2);
        var handler = MakeHandler(unit);

        await Assert.ThrowsAsync<DomainException>(() => handler.Handle(
            new CreateBookingCommand(unit.Id, Guid.NewGuid(), Today.AddDays(5), Today.AddDays(7),
                5, 0, 0, "PayOnArrival", true),
            CancellationToken.None));
    }

    [Fact]
    public async Task Handle_Throws_WhenOnlinePaymentRequested()
    {
        var owner = Guid.NewGuid();
        var (unit, _) = CreatePublishedUnit(owner);
        var handler = MakeHandler(unit);

        await Assert.ThrowsAsync<DomainException>(() => handler.Handle(
            new CreateBookingCommand(unit.Id, Guid.NewGuid(), Today.AddDays(5), Today.AddDays(7),
                2, 0, 0, "OnlinePayment", true),
            CancellationToken.None));
    }

    [Fact]
    public async Task Handle_Throws_ConflictException_WhenDatesNoLongerAvailable()
    {
        // Simulates the race this handler exists to close: HasOverlappingReservationAsync
        // (checked inside the advisory-lock-guarded transaction) says the dates are taken.
        var owner = Guid.NewGuid();
        var (unit, _) = CreatePublishedUnit(owner);
        var handler = MakeHandler(unit, hasOverlap: true);

        await Assert.ThrowsAsync<ConflictException>(() => handler.Handle(
            new CreateBookingCommand(unit.Id, Guid.NewGuid(), Today.AddDays(5), Today.AddDays(7),
                2, 0, 0, "PayOnArrival", true),
            CancellationToken.None));
    }

    [Fact]
    public async Task Handle_RequestMode_StartsAtPending_NotConfirmed()
    {
        var owner = Guid.NewGuid();
        var (unit, _) = CreatePublishedUnit(owner, instantBooking: false);
        var handler = MakeHandler(unit);

        var result = await handler.Handle(
            new CreateBookingCommand(unit.Id, Guid.NewGuid(), Today.AddDays(5), Today.AddDays(7),
                2, 0, 0, "PayOnArrival", true),
            CancellationToken.None);

        Assert.Equal("Pending", result.Status);
    }

    // ── Stubs ───────────────────────────────────────────────────────

    private sealed class StubUnitRepository : IAccommodationUnitRepository
    {
        private readonly AccommodationUnit _unit;
        public StubUnitRepository(AccommodationUnit unit) => _unit = unit;

        public Task AddAsync(AccommodationUnit unit, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<AccommodationUnit?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult<AccommodationUnit?>(id == _unit.Id ? _unit : null);
        public Task<AccommodationUnit?> GetByIdWithListingAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult<AccommodationUnit?>(id == _unit.Id ? _unit : null);
    }

    private sealed class StubBookingRepository : IBookingRepository
    {
        private readonly bool _hasOverlap;
        private readonly bool _hasOpenBookingForGuest;
        public StubBookingRepository(bool hasOverlap, bool hasOpenBookingForGuest = false)
        {
            _hasOverlap = hasOverlap;
            _hasOpenBookingForGuest = hasOpenBookingForGuest;
        }

        public Task<bool> HasOpenBookingForGuestAsync(Guid unitId, Guid guestId, DateOnly checkIn, DateOnly checkOut, CancellationToken ct = default)
            => Task.FromResult(_hasOpenBookingForGuest);

        public Task AddAsync(Booking booking, CancellationToken ct = default) => Task.CompletedTask;
        public Task<Booking?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Booking?> GetByIdWithListingAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<Booking?> GetByIdWithListingIncludingDeletedAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> CountActiveInstantBookingsAsync(Guid guestId, CancellationToken ct = default) => Task.FromResult(0);
        public Task<IReadOnlyList<UnitBookingRange>> GetBlocksForUnitAsync(Guid unitId, DateOnly today, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<UnitBookingRange?> GetBlockAsync(Guid unitId, Guid blockId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> IsUnitBookableAsync(Guid unitId, CancellationToken ct = default) => Task.FromResult(true);
        public Task<bool> HasOverlappingReservationAsync(Guid unitId, DateOnly checkIn, DateOnly checkOut, CancellationToken ct = default)
            => Task.FromResult(_hasOverlap);
        public Task AddBookingRangeAsync(UnitBookingRange range, CancellationToken ct = default) => Task.CompletedTask;
        public Task MarkRangeReservedAsync(Guid bookingId, CancellationToken ct = default) => Task.CompletedTask;
        public Task MarkRangeCheckedInAsync(Guid bookingId, CancellationToken ct = default) => Task.CompletedTask;
        public Task ReleaseRangeAsync(Guid bookingId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<Booking>> GetOverlappingPendingBookingsAsync(Guid unitId, DateOnly checkIn, DateOnly checkOut, Guid excludingBookingId, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<Booking>>([]);
        public Task<IReadOnlyList<Booking>> GetByGuestIdAsync(Guid guestId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<Booking>> GetByHostIdAsync(Guid hostId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> HasCompletedBookingAsync(Guid bookingId, Guid guestId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> HasReviewAsync(Guid bookingId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> HasActiveBookingsForListingAsync(Guid listingId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IReadOnlyList<UnitBookingRange>> GetRangesForUnitAsync(Guid unitId, DateOnly from, DateOnly to, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class StubPricingRuleRepository : IPricingRuleRepository
    {
        private readonly IReadOnlyList<PricingRule> _rules;
        public StubPricingRuleRepository(IReadOnlyList<PricingRule> rules) => _rules = rules;
        public Task<IReadOnlyList<PricingRule>> GetByRoomTypeIdAsync(Guid roomTypeId, CancellationToken ct = default) => Task.FromResult(_rules);
        public Task ReplaceForRoomTypeAsync(Guid roomTypeId, IReadOnlyList<PricingRule> rules, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class StubMinimumStayRuleRepository : IMinimumStayRuleRepository
    {
        private readonly IReadOnlyList<MinimumStayRule> _rules;
        public StubMinimumStayRuleRepository(IReadOnlyList<MinimumStayRule> rules) => _rules = rules;
        public Task<IReadOnlyList<MinimumStayRule>> GetByRoomTypeIdAsync(Guid roomTypeId, CancellationToken ct = default) => Task.FromResult(_rules);
        public Task ReplaceForRoomTypeAsync(Guid roomTypeId, IReadOnlyList<MinimumStayRule> rules, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class NoOpUnitOfWork : IUnitOfWork
    {
        public Task<int> SaveChangesAsync(CancellationToken ct = default) => Task.FromResult(1);
        public Task<bool> TrySaveChangesAsync(CancellationToken ct = default) => Task.FromResult(true);
        public Task<IReadOnlyList<object>> SaveChangesDroppingConcurrencyConflictsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<object>>(Array.Empty<object>());
        public Task BeginTransactionAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task CommitTransactionAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task RollbackTransactionAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task AcquireAdvisoryLockAsync(long key, CancellationToken ct = default) => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class NoOpNotificationService : INotificationService
    {
        public Task NotifyInvestmentProjectUpdatedAsync(Guid recipientId, Guid investmentProjectId, string projectTitle, string updateTitle, string dedupeKey, CancellationToken ct = default) => Task.CompletedTask;
        public Task PushMessageReceivedAsync(Guid recipientId, Guid senderId, Guid messageId, Guid propertyId, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyNewMessageAsync(Guid recipientId, Guid senderId, string senderName, Guid messageId, Guid propertyId, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyPropertyUpdateAsync(Guid recipientId, Guid propertyId, string propertyTitle, NotificationType type, NotificationText detail, Guid? relatedEntityId = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifySearchRequestMatchAsync(Guid recipientId, Guid propertyId, string propertyTitle, Guid searchRequestId, bool proposed, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyListingDemandAsync(Guid recipientId, Guid propertyId, string propertyTitle, int requestCount, string dedupeKey, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifySavedSearchDigestAsync(Guid recipientId, Guid savedSearchId, string? savedSearchName, int listingCount, DateTime nowUtc, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyReferralQualifiedAsync(Guid recipientId, Guid referralId, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyFavoritePriceChangedAsync(Guid recipientId, Guid propertyId, string propertyTitle, NotificationText detail, Guid priceHistoryId, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifySavedSearchMatchAsync(Guid recipientId, Guid propertyId, string propertyTitle, string savedSearchName, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyUserRatedAsync(Guid recipientId, Guid raterId, string raterName, double overallScore, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyListingExpiringSoonAsync(Guid recipientId, Guid propertyId, string propertyTitle, int daysRemaining, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyListingExpiredAsync(Guid recipientId, Guid propertyId, string propertyTitle, int graceDaysRemaining, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyAgencyInvitationReceivedAsync(Guid recipientId, Guid invitationId, string agencyName, string inviterName, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyAgencyInvitationRespondedAsync(Guid recipientId, Guid invitationId, string targetUserName, bool accepted, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyAgencyMemberInquiryAsync(Guid recipientId, Guid messageId, Guid propertyId, string propertyTitle, string agencyName, string customerName, string memberName, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyShortStayBookingUpdateAsync(Guid recipientId, Guid bookingId, string listingTitle, NotificationType type, NotificationText detail, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyServiceProviderUpdateAsync(Guid recipientId, NotificationType type, NotificationText message, Guid relatedEntityId, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyListingReportAsync(Guid recipientId, NotificationType type, NotificationText message, Guid reportId, Guid? propertyId, string dedupeKey, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyFoundingOfficeAsync(Guid recipientId, NotificationType type, NotificationText message, Guid agencyId, string dedupeKey, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyLeadReceivedAsync(Guid recipientId, NotificationText message, Guid assignmentId, string dedupeKey, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyLeadUnassignedAsync(Guid recipientId, NotificationText message, Guid relatedEntityId, string dedupeKey, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyListingInterestAsync(Guid recipientId, NotificationText message, Guid propertyId, string dedupeKey, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyLeadLifecycleAsync(Guid recipientId, NotificationType type, NotificationText message, Guid relatedEntityId, string dedupeKey, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyInvestmentOfficeAsync(Guid recipientId, NotificationType type, NotificationText message, Guid investmentProjectId, string dedupeKey, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyInvestmentInterestAsync(Guid recipientId, NotificationText message, Guid investmentProjectId, string dedupeKey, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyContactMessageAsync(Guid recipientId, NotificationText message, Guid contactMessageId, string dedupeKey, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyBillingAsync(Guid recipientId, NotificationType type, NotificationText message, Guid? relatedEntityId, string? dedupeKey, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyValuationInquiryExpiredAsync(Guid recipientId, Guid inquiryId, bool hadPreliminaryEstimate, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyValuationOfficeInvitationExpiredAsync(Guid recipientId, Guid invitationId, Guid inquiryId, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyValuationOfficeInvitedAsync(Guid recipientId, Guid invitationId, Guid inquiryId, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyValuationResultReadyAsync(Guid recipientId, Guid inquiryId, CancellationToken ct = default) => Task.CompletedTask;
        public Task NotifyValuationInquiryReminderSoonAsync(Guid recipientId, Guid inquiryId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<NotificationDto>> GetUserNotificationsAsync(Guid userId, int page, int pageSize, CancellationToken ct = default) => throw new NotImplementedException();
        public Task MarkAsReadAsync(Guid notificationId, Guid userId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task MarkAllAsReadAsync(Guid userId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<int> GetUnreadCountAsync(Guid userId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> DeleteNotificationAsync(Guid notificationId, Guid userId, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<bool> SoftDeleteNotificationAsync(Guid notificationId, Guid userId, CancellationToken ct = default) => throw new NotImplementedException();
    }
}
