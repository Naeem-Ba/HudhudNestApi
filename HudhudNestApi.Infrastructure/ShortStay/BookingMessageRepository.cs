using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.ShortStay.Interfaces;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.ShortStay;

public sealed class BookingMessageRepository : IBookingMessageRepository
{
    private readonly AppDbContext _db;
    public BookingMessageRepository(AppDbContext db) => _db = db;

    public async Task AddAsync(BookingMessage message, CancellationToken ct = default)
        => await _db.ShortStayBookingMessages.AddAsync(message, ct);

    public async Task<IReadOnlyList<BookingMessage>> GetThreadAsync(Guid bookingId, CancellationToken ct = default)
        => await _db.ShortStayBookingMessages
            .Where(m => m.BookingId == bookingId)
            .OrderBy(m => m.CreatedAt)
            .ThenBy(m => m.Id)
            .ToListAsync(ct);

    public async Task<bool> AnyAsync(Guid bookingId, CancellationToken ct = default)
        => await _db.ShortStayBookingMessages.AsNoTracking().AnyAsync(m => m.BookingId == bookingId, ct);

    public async Task<int> CountSentSinceAsync(Guid bookingId, Guid senderId, DateTime sinceUtc, CancellationToken ct = default)
        => await _db.ShortStayBookingMessages.AsNoTracking()
            .CountAsync(m => m.BookingId == bookingId && m.SenderUserId == senderId && m.CreatedAt >= sinceUtc, ct);

    public async Task<bool> HasRecentUnreadAsync(
        Guid bookingId, Guid senderId, Guid receiverId, DateTime sinceUtc, CancellationToken ct = default)
        => await _db.ShortStayBookingMessages.AsNoTracking().AnyAsync(m =>
            m.BookingId == bookingId && m.SenderUserId == senderId && m.ReceiverUserId == receiverId &&
            m.ReadAt == null && m.CreatedAt >= sinceUtc, ct);

    public async Task<IReadOnlyDictionary<Guid, int>> CountUnreadAsync(
        Guid receiverId, IReadOnlyCollection<Guid> bookingIds, CancellationToken ct = default)
    {
        if (bookingIds.Count == 0) return new Dictionary<Guid, int>();

        return await _db.ShortStayBookingMessages.AsNoTracking()
            .Where(m => m.ReceiverUserId == receiverId && m.ReadAt == null && bookingIds.Contains(m.BookingId))
            .GroupBy(m => m.BookingId)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count, ct);
    }
}
