using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.ShortStay.Interfaces;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Application.Common.Paging;

namespace HudhudNestApi.Infrastructure.ShortStay;

public sealed class ShortStayReviewRepository : IShortStayReviewRepository
{
    private readonly AppDbContext _db;
    public ShortStayReviewRepository(AppDbContext db) => _db = db;

    public async Task AddAsync(ShortStayReview review, CancellationToken ct = default)
        => await _db.ShortStayReviews.AddAsync(review, ct);

    public async Task<(IReadOnlyList<ShortStayReviewRow> Items, double Average, int TotalCount)> GetPageByListingIdAsync(
        Guid listingId, int page, int pageSize, CancellationToken ct = default)
    {
        var query = _db.ShortStayReviews.AsNoTracking().Where(r => r.ShortStayListingId == listingId);
        var total = await query.CountAsync(ct);
        var average = total == 0 ? 0d : await query.AverageAsync(r => (double)r.Rating, ct);

        var rows = await (
                from review in query
                join account in _db.UserAccounts on review.ReviewerId equals account.Id into accounts
                from account in accounts.DefaultIfEmpty()
                orderby review.CreatedAt descending
                select new { Review = review, Account = account })
            .SkipPage(page, pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        // Public endpoint: the reviewer is shown by DisplayName, else "First L." - never the full legal name.
        var items = rows
            .Select(x => new ShortStayReviewRow(
                x.Review.Id,
                x.Review.ReviewerId,
                x.Account?.GetPublicName() is { Length: > 0 } publicName ? publicName : "مجهول",
                x.Account?.ProfileImageUrl,
                x.Review.Rating,
                x.Review.Comment,
                x.Review.CreatedAt))
            .ToList();

        return (items, average, total);
    }

    public async Task<IReadOnlyDictionary<Guid, (double Average, int Count)>> GetRatingSummariesAsync(
        IReadOnlyCollection<Guid> listingIds, CancellationToken ct = default)
    {
        if (listingIds.Count == 0)
            return new Dictionary<Guid, (double, int)>();

        var rows = await _db.ShortStayReviews.AsNoTracking()
            .Where(r => listingIds.Contains(r.ShortStayListingId))
            .GroupBy(r => r.ShortStayListingId)
            .Select(g => new { ListingId = g.Key, Average = g.Average(r => (double)r.Rating), Count = g.Count() })
            .ToListAsync(ct);

        return rows.ToDictionary(row => row.ListingId, row => (row.Average, row.Count));
    }

    public async Task<IReadOnlySet<Guid>> GetReviewedBookingIdsAsync(IReadOnlyCollection<Guid> bookingIds, CancellationToken ct = default)
    {
        if (bookingIds.Count == 0)
            return new HashSet<Guid>();

        var ids = await _db.ShortStayReviews.AsNoTracking()
            .Where(r => bookingIds.Contains(r.BookingId))
            .Select(r => r.BookingId)
            .ToListAsync(ct);
        return ids.ToHashSet();
    }

    public async Task<IReadOnlyList<ShortStayReview>> GetByListingIdAsync(Guid listingId, CancellationToken ct = default)
        => await _db.ShortStayReviews
            .Where(r => r.ShortStayListingId == listingId)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(ct);
}
