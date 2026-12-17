using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Services.DTOs;
using HudhudNestApi.Application.Services.Interfaces;
using HudhudNestApi.Domain.Services.Entities;
using HudhudNestApi.Domain.Services.Enums;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Application.Common.Paging;

namespace HudhudNestApi.Infrastructure.Services;

public sealed class ServiceReviewRepository : IServiceReviewRepository
{
    private readonly AppDbContext _db;
    public ServiceReviewRepository(AppDbContext db) => _db = db;

    public async Task AddAsync(ServiceReview review, CancellationToken ct = default)
        => await _db.ServiceReviews.AddAsync(review, ct);

    public async Task<bool> ExistsForRequestAsync(Guid serviceRequestId, CancellationToken ct = default)
        => await _db.ServiceReviews.AnyAsync(r => r.ServiceRequestId == serviceRequestId, ct);

    public async Task<IReadOnlyList<ServiceReview>> GetByProviderIdAsync(
        Guid serviceProviderId, int page, int pageSize,
        ServiceReviewSort sort = ServiceReviewSort.Newest,
        ServiceCategory? category = null,
        CancellationToken ct = default)
    {
        var query = _db.ServiceReviews.Where(r => r.ServiceProviderId == serviceProviderId && !r.IsHidden);
        // A category filter goes through the request each review belongs to; no other category's review can match.
        if (category is { } wanted)
            query = query.Where(r => _db.ServiceRequests.Any(q => q.Id == r.ServiceRequestId && q.Category == wanted));
        // Id is the last key so a page boundary never repeats or skips a row with the same stars and date.
        var ordered = sort switch
        {
            ServiceReviewSort.Highest => query.OrderByDescending(r => r.Rating).ThenByDescending(r => r.CreatedAt).ThenBy(r => r.Id),
            ServiceReviewSort.Lowest => query.OrderBy(r => r.Rating).ThenByDescending(r => r.CreatedAt).ThenBy(r => r.Id),
            _ => query.OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id),
        };
        return await ordered.SkipPage(page, pageSize).Take(pageSize).ToListAsync(ct);
    }

    public async Task<ServiceReviewSummaryDto> GetSummaryAsync(Guid serviceProviderId, CancellationToken ct = default)
    {
        var rows = await _db.ServiceReviews
            .Where(r => r.ServiceProviderId == serviceProviderId && !r.IsHidden)
            .GroupBy(r => 1)
            .Select(g => new
            {
                Count = g.Count(),
                Average = g.Average(x => (double)x.Rating),
                S1 = g.Count(x => x.Rating == 1),
                S2 = g.Count(x => x.Rating == 2),
                S3 = g.Count(x => x.Rating == 3),
                S4 = g.Count(x => x.Rating == 4),
                S5 = g.Count(x => x.Rating == 5),
                Quality = g.Average(x => (double?)x.QualityRating),
                Punctuality = g.Average(x => (double?)x.PunctualityRating),
                Professionalism = g.Average(x => (double?)x.ProfessionalismRating),
                Value = g.Average(x => (double?)x.ValueRating),
                Responsiveness = g.Average(x => (double?)x.ResponsivenessRating),
            })
            .FirstOrDefaultAsync(ct);

        if (rows is null)
            return new ServiceReviewSummaryDto(serviceProviderId, null, 0, new[] { 0, 0, 0, 0, 0 }, null, null, null, null, null,
                Array.Empty<ServiceCategoryRatingDto>());

        // One grouped query for the per-category view, so the summary stays at two queries however many categories exist.
        var byCategory = await (
            from review in _db.ServiceReviews
            join request in _db.ServiceRequests on review.ServiceRequestId equals request.Id
            where review.ServiceProviderId == serviceProviderId && !review.IsHidden
            group review by request.Category into g
            select new { Category = g.Key, Count = g.Count(), Average = g.Average(x => (double)x.Rating) })
            .ToListAsync(ct);
        var categories = byCategory
            .OrderByDescending(x => x.Count).ThenBy(x => (int)x.Category)
            .Select(x => new ServiceCategoryRatingDto(
                x.Category.ToString(), x.Count,
                x.Count >= ServiceCategoryRatingDto.MinReviewsForAverage ? x.Average : null))
            .ToList();

        return new ServiceReviewSummaryDto(
            serviceProviderId, rows.Average, rows.Count, new[] { rows.S1, rows.S2, rows.S3, rows.S4, rows.S5 },
            rows.Quality, rows.Punctuality, rows.Professionalism, rows.Value, rows.Responsiveness, categories);
    }

    public async Task<IReadOnlyDictionary<Guid, (double? Average, int Count)>> GetOfferingRatingSummariesAsync(
        IReadOnlyCollection<Guid> offeringIds, CancellationToken ct = default)
    {
        if (offeringIds.Count == 0)
            return new Dictionary<Guid, (double? Average, int Count)>();

        var rows = await (
            from review in _db.ServiceReviews
            join request in _db.ServiceRequests on review.ServiceRequestId equals request.Id
            where !review.IsHidden && offeringIds.Contains(request.ServiceOfferingId)
            group review by request.ServiceOfferingId into g
            select new { OfferingId = g.Key, Average = g.Average(x => (double)x.Rating), Count = g.Count() })
            .ToListAsync(ct);

        return rows.ToDictionary(x => x.OfferingId, x => ((double?)x.Average, x.Count));
    }

    public async Task<ServiceReview?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => await _db.ServiceReviews.FirstOrDefaultAsync(r => r.Id == id, ct);

    public async Task<ServiceReview?> GetByRequestIdAsync(Guid serviceRequestId, CancellationToken ct = default)
        => await _db.ServiceReviews.FirstOrDefaultAsync(r => r.ServiceRequestId == serviceRequestId, ct);

    public async Task<(double? Average, int Count)> GetRatingSummaryAsync(
        Guid serviceProviderId, CancellationToken ct = default)
    {
        var ratings = await _db.ServiceReviews
            .Where(r => r.ServiceProviderId == serviceProviderId && !r.IsHidden)
            .Select(r => r.Rating)
            .ToListAsync(ct);

        if (ratings.Count == 0)
            return (null, 0);

        return (ratings.Average(), ratings.Count);
    }
}
