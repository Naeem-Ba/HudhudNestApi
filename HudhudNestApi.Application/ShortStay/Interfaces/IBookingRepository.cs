using HudhudNestApi.Domain.ShortStay.Entities;

namespace HudhudNestApi.Application.ShortStay.Interfaces;

public interface IBookingRepository
{
    Task AddAsync(Booking booking, CancellationToken ct = default);
    Task<Booking?> GetByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>True when the unit has any Reserved/CheckedIn range overlapping [checkIn, checkOut).
    /// This is a defense-in-depth check done inside the advisory-lock-protected transaction —
    /// the DB-level EXCLUDE constraint (see AddShortStayAvailability migration) is the real
    /// guarantee and will still reject a race that slips past this check.</summary>
    /// <summary>
    /// True when the dates collide with a Reserved/CheckedIn booking or a host Blocked range. The unit lock
    /// makes the check-then-write safe; the DB EXCLUDE constraint only covers the booking ranges.
    /// </summary>
    Task<bool> HasOverlappingReservationAsync(
        Guid unitId,
        DateOnly checkIn,
        DateOnly checkOut,
        CancellationToken ct = default);

    /// <summary>
    /// True when this guest already holds an unfinished booking (Pending, Approved, DepositPaid or Confirmed) on the
    /// unit whose dates overlap [checkIn, checkOut). Run inside the unit lock, like the overlap check.
    /// </summary>
    Task<bool> HasOpenBookingForGuestAsync(
        Guid unitId,
        Guid guestId,
        DateOnly checkIn,
        DateOnly checkOut,
        CancellationToken ct = default);

    Task AddBookingRangeAsync(UnitBookingRange range, CancellationToken ct = default);

    /// <summary>Moves the booking's date range from Pending to Reserved (called on Approve/instant-Confirm).</summary>
    Task MarkRangeReservedAsync(Guid bookingId, CancellationToken ct = default);

    /// <summary>Moves the booking's date range from Reserved to CheckedIn (called on CheckIn).</summary>
    Task MarkRangeCheckedInAsync(Guid bookingId, CancellationToken ct = default);

    /// <summary>Removes the booking's held date range entirely (called on Reject/Cancel/Expire —
    /// frees the dates immediately for other guests).</summary>
    Task ReleaseRangeAsync(Guid bookingId, CancellationToken ct = default);

    /// <summary>Loads a booking together with its Unit -&gt; RoomType -&gt; ShortStayListing chain,
    /// needed to resolve host ownership and listing title without extra round-trips.</summary>
    Task<Booking?> GetByIdWithListingAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Same as <see cref="GetByIdWithListingAsync"/> but also finds a booking whose listing was deleted.
    /// Only for the actions that must stay possible after a delete: the guest cancelling, the host
    /// rejecting, and the guest reviewing a finished stay (QA Phase 9, P9-D02 and P9-D08).
    /// </summary>
    Task<Booking?> GetByIdWithListingIncludingDeletedAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// True while the unit can still take a booking: unit active, listing published and not deleted.
    /// Read again under the unit lock so a delete or unpublish that won the race is seen.
    /// </summary>
    Task<bool> IsUnitBookableAsync(Guid unitId, CancellationToken ct = default);

    /// <summary>Rejects every other Pending booking for the same unit whose dates overlap the
    /// just-approved booking (spec Scenario D: approving one request auto-clears the rest).</summary>
    Task<IReadOnlyList<Booking>> GetOverlappingPendingBookingsAsync(
        Guid unitId,
        DateOnly checkIn,
        DateOnly checkOut,
        Guid excludingBookingId,
        CancellationToken ct = default);

    Task<IReadOnlyList<Booking>> GetByGuestIdAsync(Guid guestId, CancellationToken ct = default);

    /// <summary>Bookings for every unit owned by this host, across all their listings.</summary>
    Task<IReadOnlyList<Booking>> GetByHostIdAsync(Guid hostId, CancellationToken ct = default);

    Task<bool> HasCompletedBookingAsync(Guid bookingId, Guid guestId, CancellationToken ct = default);

    /// <summary>
    /// Whether any unit of this listing has a booking that is still in progress (pending through checked
    /// out, i.e. not yet completed, rejected, cancelled, expired or a no-show). Such a listing cannot be deleted.
    /// </summary>
    Task<bool> HasActiveBookingsForListingAsync(Guid listingId, CancellationToken ct = default);
    Task<bool> HasReviewAsync(Guid bookingId, CancellationToken ct = default);

    /// <summary>Every held/blocked range for a unit that overlaps [from, to) — the calendar view.</summary>
    /// <summary>Unfinished instant bookings of one guest (Pending .. Confirmed), for the per-guest cap.</summary>
    Task<int> CountActiveInstantBookingsAsync(Guid guestId, CancellationToken ct = default);

    /// <summary>Host blocks of a unit that have not ended yet, oldest first.</summary>
    Task<IReadOnlyList<UnitBookingRange>> GetBlocksForUnitAsync(Guid unitId, DateOnly today, CancellationToken ct = default);

    /// <summary>A host block by id (tracked), or null when the id is not a block of that unit.</summary>
    Task<UnitBookingRange?> GetBlockAsync(Guid unitId, Guid blockId, CancellationToken ct = default);

    Task<IReadOnlyList<UnitBookingRange>> GetRangesForUnitAsync(
        Guid unitId, DateOnly from, DateOnly to, CancellationToken ct = default);
}
