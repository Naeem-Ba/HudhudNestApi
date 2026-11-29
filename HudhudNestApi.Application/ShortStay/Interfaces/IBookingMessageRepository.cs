using HudhudNestApi.Domain.ShortStay.Entities;

namespace HudhudNestApi.Application.ShortStay.Interfaces;

public interface IBookingMessageRepository
{
    Task AddAsync(BookingMessage message, CancellationToken ct = default);

    /// <summary>The whole thread of one booking, oldest first (tracked, so the reader can stamp ReadAt).</summary>
    Task<IReadOnlyList<BookingMessage>> GetThreadAsync(Guid bookingId, CancellationToken ct = default);

    Task<bool> AnyAsync(Guid bookingId, CancellationToken ct = default);

    Task<int> CountSentSinceAsync(Guid bookingId, Guid senderId, DateTime sinceUtc, CancellationToken ct = default);

    /// <summary>True when the receiver already has an unread message from this sender on the booking newer than <paramref name="sinceUtc"/>.</summary>
    Task<bool> HasRecentUnreadAsync(Guid bookingId, Guid senderId, Guid receiverId, DateTime sinceUtc, CancellationToken ct = default);

    /// <summary>Unread messages per booking for the receiver, over the given bookings (one query).</summary>
    Task<IReadOnlyDictionary<Guid, int>> CountUnreadAsync(Guid receiverId, IReadOnlyCollection<Guid> bookingIds, CancellationToken ct = default);
}
