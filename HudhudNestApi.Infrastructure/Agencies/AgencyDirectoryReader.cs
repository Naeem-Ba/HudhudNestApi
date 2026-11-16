using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Agencies.Directory;
using HudhudNestApi.Application.Common.Paging;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Investments.Enums;
using HudhudNestApi.Domain.Users.Enums;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Plans;

namespace HudhudNestApi.Infrastructure.Agencies;

/// <summary>
/// Untracked projections for the offices directory and the admin office list.
///
/// "Listed" (public) means: active, not deleted, and the owner's plan is current or ended less than
/// <see cref="AgencyPlanSuspensionHostedService.GracePeriod"/> ago. After that the sweep hides the office's
/// listings, so the directory stops listing the office too. The office page itself stays reachable by
/// its link (printed QR codes must not break); only the directory follows this rule.
///
/// "Active listings" means on-market properties (<c>Property.OnMarket</c>, written out here because it has
/// to sit inside a correlated subquery) plus published short stays attributed to the office.
/// </summary>
public sealed class AgencyDirectoryReader : IAgencyDirectoryReader
{
    private const string LikeEscape = "\\";

    private readonly AppDbContext _db;

    public AgencyDirectoryReader(AppDbContext db) => _db = db;

    private sealed class Row
    {
        public Agency Agency { get; init; } = null!;
        public int ActiveCount { get; init; }
        public int RatingCount { get; init; }

        /// <summary>Mean of the four criteria over all ratings; null when the office has none. Computed with
        /// AVG rather than sum/count so no expression can ever divide by zero.</summary>
        public double? RatingAverage { get; init; }
    }

    private IQueryable<Agency> Listed(DateTime nowUtc)
    {
        var cutoff = nowUtc - AgencyPlanSuspensionHostedService.GracePeriod;
        return from agency in _db.Agencies.AsNoTracking()
               join owner in _db.UserAccounts.AsNoTracking() on agency.OwnerUserId equals owner.Id
               where agency.IsActive
                     && !owner.IsDeleted
                     && owner.PlanId != null
                     && owner.PlanStatus == PlanStatus.Active
                     && (owner.PlanExpiresAt == null || owner.PlanExpiresAt > cutoff)
               select agency;
    }

    private IQueryable<Row> WithStats(IQueryable<Agency> agencies, DateTime nowUtc)
        => agencies.Select(a => new Row
        {
            Agency = a,
            ActiveCount =
                _db.Properties.Count(p => p.AgencyId == a.Id
                                          && p.IsPublished
                                          && (p.Status == PropertyStatus.Available || p.Status == PropertyStatus.Reserved)
                                          && (p.ExpiresAt == null || p.ExpiresAt > nowUtc))
                + _db.ShortStayListings.Count(l => l.AgencyId == a.Id && l.IsPublished),
            RatingCount = _db.AgencyRatings.Count(r => r.AgencyId == a.Id),
            RatingAverage = _db.AgencyRatings
                .Where(r => r.AgencyId == a.Id)
                .Average(r => (double?)(r.Service + r.Professionalism + r.Reliability + r.OverallExperience) / 4.0),
        });

    public async Task<PagedResult<AgencyDirectoryItemDto>> SearchAsync(
        AgencyDirectoryFilter filter, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var agencies = Listed(now);

        if (filter.Search is { } search)
        {
            var like = $"%{EscapeLike(search)}%";
            agencies = agencies.Where(a => EF.Functions.ILike(a.Name, like, LikeEscape));
        }

        if (filter.GovernorateId is { } governorateId)
            agencies = agencies.Where(a => a.GovernorateId == governorateId);
        if (filter.DistrictId is { } districtId)
            agencies = agencies.Where(a => a.DistrictId == districtId);
        if (filter.NeighborhoodId is { } neighborhoodId)
            agencies = agencies.Where(a => a.NeighborhoodId == neighborhoodId);

        if (filter.VerifiedOnly)
            agencies = agencies.Where(a => a.VerificationStatus == AgencyVerificationStatus.Verified);

        agencies = ApplyListingFilter(agencies, filter.Deal, filter.PropertyTypeId, now);

        var rows = WithStats(agencies, now);

        if (filter.MinRating is { } minRating)
            rows = rows.Where(r => r.RatingAverage != null && r.RatingAverage >= minRating);

        var total = await rows.CountAsync(ct);

        rows = filter.Sort switch
        {
            AgencyDirectorySort.TopRated => rows
                .OrderByDescending(r => r.RatingAverage ?? 0)
                .ThenByDescending(r => r.RatingCount)
                .ThenByDescending(r => r.Agency.CreatedAt)
                .ThenBy(r => r.Agency.Id),
            AgencyDirectorySort.Newest => rows
                .OrderByDescending(r => r.Agency.CreatedAt)
                .ThenBy(r => r.Agency.Id),
            _ => rows
                .OrderByDescending(r => r.ActiveCount)
                .ThenByDescending(r => r.Agency.CreatedAt)
                .ThenBy(r => r.Agency.Id),
        };

        var page = await rows
            .SkipPage(filter.Page, filter.PageSize)
            .Take(filter.PageSize)
            .Select(r => new AgencyDirectoryItemDto(
                r.Agency.Id,
                r.Agency.Name,
                r.Agency.Slug,
                r.Agency.LogoUrl,
                r.Agency.Description,
                r.Agency.ContactPhone,
                r.Agency.ContactEmail,
                r.Agency.City,
                r.Agency.GovernorateId,
                r.Agency.DistrictId,
                r.Agency.NeighborhoodId,
                r.Agency.VerificationStatus,
                r.ActiveCount,
                Math.Round(r.RatingAverage ?? 0, 1),
                r.RatingCount,
                r.Agency.CreatedAt))
            .ToListAsync(ct);

        return new PagedResult<AgencyDirectoryItemDto>
        {
            Items = page,
            TotalCount = total,
            Page = filter.Page,
            PageSize = filter.PageSize,
        };
    }

    /// <summary>
    /// Deal and property type describe ONE listing: "offices with a flat for rent" needs a single listing
    /// that is both, not a flat for sale plus some other listing for rent. Property type applies to
    /// properties only (short stays have accommodation types), so it is ignored for <see cref="AgencyDirectoryDeal.ShortStay"/>.
    /// </summary>
    private IQueryable<Agency> ApplyListingFilter(
        IQueryable<Agency> agencies, AgencyDirectoryDeal? deal, int? propertyTypeId, DateTime nowUtc)
    {
        switch (deal)
        {
            case AgencyDirectoryDeal.ShortStay:
                return agencies.Where(a => _db.ShortStayListings.Any(l => l.AgencyId == a.Id && l.IsPublished));

            case AgencyDirectoryDeal.Investment:
                return agencies.Where(a => _db.InvestmentProjects.Any(i =>
                    i.Status == InvestmentProjectStatus.Published
                    && _db.Properties.Any(p => p.Id == i.PropertyId
                                               && p.AgencyId == a.Id
                                               && (propertyTypeId == null || p.PropertyTypeId == propertyTypeId))));

            case null when propertyTypeId is null:
                return agencies;
        }

        var listingTypes = deal switch
        {
            AgencyDirectoryDeal.Sale => new[] { ListingType.ForSale, ListingType.ForRentAndSale },
            AgencyDirectoryDeal.Rent => new[] { ListingType.ForRent, ListingType.ForRentAndSale },
            _ => null,
        };

        return agencies.Where(a => _db.Properties.Any(p =>
            p.AgencyId == a.Id
            && p.IsPublished
            && (p.Status == PropertyStatus.Available || p.Status == PropertyStatus.Reserved)
            && (p.ExpiresAt == null || p.ExpiresAt > nowUtc)
            && (listingTypes == null || listingTypes.Contains(p.ListingType))
            && (propertyTypeId == null || p.PropertyTypeId == propertyTypeId)));
    }

    private sealed class FacetRow
    {
        public int Id { get; init; }
        public int Count { get; init; }
    }

    public async Task<AgencyDirectoryFacetsDto> GetFacetsAsync(
        int? governorateId, int? districtId, CancellationToken ct = default)
    {
        var listed = Listed(DateTime.UtcNow);

        var governorates = await listed
            .Where(a => a.GovernorateId != null)
            .GroupBy(a => a.GovernorateId!.Value)
            .Select(g => new FacetRow { Id = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var districts = governorateId is { } gid
            ? await listed
                .Where(a => a.GovernorateId == gid && a.DistrictId != null)
                .GroupBy(a => a.DistrictId!.Value)
                .Select(g => new FacetRow { Id = g.Key, Count = g.Count() })
                .ToListAsync(ct)
            : new List<FacetRow>();

        var neighborhoods = districtId is { } did
            ? await listed
                .Where(a => a.DistrictId == did && a.NeighborhoodId != null)
                .GroupBy(a => a.NeighborhoodId!.Value)
                .Select(g => new FacetRow { Id = g.Key, Count = g.Count() })
                .ToListAsync(ct)
            : new List<FacetRow>();

        var total = await listed.CountAsync(ct);

        // Ordered in memory: a handful of rows, and EF cannot order a grouped projection by its aggregate.
        static IReadOnlyList<AgencyDirectoryFacetDto> Ordered(List<FacetRow> rows)
            => rows.OrderByDescending(r => r.Count).ThenBy(r => r.Id)
                .Select(r => new AgencyDirectoryFacetDto(r.Id, r.Count)).ToList();

        return new AgencyDirectoryFacetsDto(Ordered(governorates), Ordered(districts), Ordered(neighborhoods), total);
    }

    public Task<AgencyListingBadgeDto?> GetListingBadgeAsync(Guid agencyId, CancellationToken ct = default)
        => WithStats(_db.Agencies.AsNoTracking().Where(a => a.Id == agencyId && a.IsActive), DateTime.UtcNow)
            .Select(r => new AgencyListingBadgeDto(
                r.Agency.Name,
                r.Agency.Slug,
                r.Agency.LogoUrl,
                r.Agency.VerificationStatus == AgencyVerificationStatus.Verified,
                Math.Round(r.RatingAverage ?? 0, 1),
                r.RatingCount))
            .FirstOrDefaultAsync(ct);

    public Task<int> CountActiveListingsAsync(Guid agencyId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        return WithStats(_db.Agencies.AsNoTracking().Where(a => a.Id == agencyId), now)
            .Select(r => r.ActiveCount)
            .FirstOrDefaultAsync(ct);
    }

    private IQueryable<AdminAgencySummaryDto> AdminProjection(IQueryable<Agency> agencies, DateTime nowUtc)
        => from row in WithStats(agencies, nowUtc)
           join owner in _db.UserAccounts.AsNoTracking() on row.Agency.OwnerUserId equals owner.Id
           select new AdminAgencySummaryDto(
               row.Agency.Id,
               row.Agency.Name,
               row.Agency.Slug,
               row.Agency.IsActive,
               row.Agency.VerificationStatus,
               row.Agency.VerifiedAt,
               row.Agency.LicenseNumber,
               row.Agency.ContactPhone,
               row.Agency.ContactEmail,
               row.Agency.GovernorateId,
               owner.Id,
               owner.DisplayName ?? (owner.FirstName + " " + owner.LastName),
               _db.UserAccounts.Count(u => u.AgencyId == row.Agency.Id && !u.IsDeleted),
               row.ActiveCount,
               row.Agency.CreatedAt);

    public async Task<PagedResult<AdminAgencySummaryDto>> SearchForAdminAsync(
        AdminAgencyFilter filter, CancellationToken ct = default)
    {
        var agencies = _db.Agencies.AsNoTracking();

        if (filter.Status is { } status)
            agencies = agencies.Where(a => a.VerificationStatus == status);

        if (filter.Search is { } search)
        {
            var like = $"%{EscapeLike(search)}%";
            agencies = agencies.Where(a =>
                EF.Functions.ILike(a.Name, like, LikeEscape)
                || EF.Functions.ILike(a.Slug, like, LikeEscape)
                || (a.LicenseNumber != null && EF.Functions.ILike(a.LicenseNumber, like, LikeEscape)));
        }

        var total = await agencies.CountAsync(ct);

        // Pending first: that is the admin's queue. Then newest.
        var ordered = agencies
            .OrderByDescending(a => a.VerificationStatus == AgencyVerificationStatus.Pending)
            .ThenByDescending(a => a.CreatedAt)
            .ThenBy(a => a.Id)
            .SkipPage(filter.Page, filter.PageSize)
            .Take(filter.PageSize);

        var items = await AdminProjection(ordered, DateTime.UtcNow).ToListAsync(ct);

        return new PagedResult<AdminAgencySummaryDto>
        {
            Items = items,
            TotalCount = total,
            Page = filter.Page,
            PageSize = filter.PageSize,
        };
    }

    public Task<AdminAgencySummaryDto?> GetForAdminAsync(Guid agencyId, CancellationToken ct = default)
        => AdminProjection(_db.Agencies.AsNoTracking().Where(a => a.Id == agencyId), DateTime.UtcNow)
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<AgencyVerificationEventDto>> GetVerificationHistoryAsync(
        Guid agencyId, CancellationToken ct = default)
        => await (
            from e in _db.AgencyVerificationEvents.AsNoTracking()
            join actor in _db.UserAccounts.AsNoTracking() on e.ActorUserId equals actor.Id
            where e.AgencyId == agencyId
            orderby e.CreatedAt descending
            select new AgencyVerificationEventDto(
                e.Id,
                e.FromStatus,
                e.ToStatus,
                e.ActorUserId,
                actor.DisplayName ?? (actor.FirstName + " " + actor.LastName),
                e.Reason,
                e.CreatedAt))
            .ToListAsync(ct);

    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
