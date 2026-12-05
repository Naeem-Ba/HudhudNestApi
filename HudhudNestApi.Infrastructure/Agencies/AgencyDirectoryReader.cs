using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Agencies.Directory;
using HudhudNestApi.Application.Common.Paging;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Enums;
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
/// "Active listings" are defined once, in <see cref="OfficeListingRules"/>: on-market properties, published short
/// stays and published investment projects the office offers.
/// </summary>
public sealed class AgencyDirectoryReader : IAgencyDirectoryReader
{
    private const string LikeEscape = "\\";

    private readonly AppDbContext _db;

    public AgencyDirectoryReader(AppDbContext db) => _db = db;

    private sealed class Row
    {
        public Agency Agency { get; init; } = null!;

        /// <summary>One bucket per kind of live listing; every listing is in exactly one (see OfficeListingCountsDto).</summary>
        public int SaleCount { get; init; }
        public int RentCount { get; init; }
        public int SaleAndRentCount { get; init; }
        public int ShortStayCount { get; init; }
        public int InvestmentCount { get; init; }
        public int RatingCount { get; init; }
        public bool IsFoundingOffice { get; init; }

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
            SaleCount = OfficeListingRules.LiveProperties(_db, nowUtc)
                .Count(p => p.AgencyId == a.Id && p.ListingType == ListingType.ForSale),
            RentCount = OfficeListingRules.LiveProperties(_db, nowUtc)
                .Count(p => p.AgencyId == a.Id && p.ListingType == ListingType.ForRent),
            SaleAndRentCount = OfficeListingRules.LiveProperties(_db, nowUtc)
                .Count(p => p.AgencyId == a.Id && p.ListingType == ListingType.ForRentAndSale),
            ShortStayCount = OfficeListingRules.LiveShortStays(_db).Count(l => l.AgencyId == a.Id),
            InvestmentCount = OfficeListingRules.LiveInvestments(_db).Count(i => i.OfferingAgencyId == a.Id),
            IsFoundingOffice = _db.FoundingOfficeBadges.Any(b => b.AgencyId == a.Id && b.Status == FoundingOfficeBadgeStatus.Active),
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

        // A place matches the office's own address or any of its branches.
        if (filter.GovernorateId is { } governorateId)
            agencies = agencies.Where(a => a.GovernorateId == governorateId
                                           || _db.AgencyBranches.Any(b => b.AgencyId == a.Id && b.GovernorateId == governorateId));
        if (filter.DistrictId is { } districtId)
            agencies = agencies.Where(a => a.DistrictId == districtId
                                           || _db.AgencyBranches.Any(b => b.AgencyId == a.Id && b.DistrictId == districtId));
        if (filter.NeighborhoodId is { } neighborhoodId)
            agencies = agencies.Where(a => a.NeighborhoodId == neighborhoodId
                                           || _db.AgencyBranches.Any(b => b.AgencyId == a.Id && b.NeighborhoodId == neighborhoodId));

        Dictionary<Guid, NearestBranchRow>? nearest = null;
        if (filter.IsNearby)
        {
            nearest = await NearestBranchesAsync(filter.Latitude!.Value, filter.Longitude!.Value, filter.RadiusKm!.Value, ct);
            var ids = nearest.Keys.ToList();
            agencies = agencies.Where(a => ids.Contains(a.Id));
        }

        if (filter.VerifiedOnly)
            agencies = agencies.Where(a => a.VerificationStatus == AgencyVerificationStatus.Verified);

        agencies = ApplyListingFilter(agencies, filter.Deal, filter.PropertyTypeId, now);

        var rows = WithStats(agencies, now);

        if (filter.MinRating is { } minRating)
            rows = rows.Where(r => r.RatingAverage != null && r.RatingAverage >= minRating);

        if (nearest is not null && filter.Sort == AgencyDirectorySort.Nearest)
            return await NearestPageAsync(rows, nearest, filter, ct);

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
                .OrderByDescending(r => r.SaleCount + r.RentCount + r.SaleAndRentCount + r.ShortStayCount + r.InvestmentCount)
                .ThenByDescending(r => r.Agency.CreatedAt)
                .ThenBy(r => r.Agency.Id),
        };

        var page = await Project(rows.SkipPage(filter.Page, filter.PageSize).Take(filter.PageSize)).ToListAsync(ct);

        return new PagedResult<AgencyDirectoryItemDto>
        {
            Items = nearest is null ? page : page.Select(item => WithDistance(item, nearest)).ToList(),
            TotalCount = total,
            Page = filter.Page,
            PageSize = filter.PageSize,
        };
    }

    private static IQueryable<AgencyDirectoryItemDto> Project(IQueryable<Row> rows)
        => rows.Select(r => new AgencyDirectoryItemDto(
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
                r.SaleCount + r.RentCount + r.SaleAndRentCount + r.ShortStayCount + r.InvestmentCount,
                Math.Round(r.RatingAverage ?? 0, 1),
                r.RatingCount,
                r.Agency.CreatedAt,
                null,
                null,
                new OfficeListingCountsDto(r.SaleCount, r.RentCount, r.SaleAndRentCount, r.ShortStayCount, r.InvestmentCount),
                r.IsFoundingOffice));

    private sealed class NearestBranchRow
    {
        public Guid AgencyId { get; init; }
        public string BranchName { get; init; } = string.Empty;
        public double DistanceMeters { get; init; }
    }

    /// <summary>Most offices "near me" ever considers. Inside 50 km this is far above any real count; it only
    /// bounds the work if the data ever grows past it.</summary>
    internal const int NearbyCandidateCap = 2000;

    /// <summary>
    /// The nearest branch of every office with a branch inside the radius. Same geography functions as the
    /// listings' nearby search (ST_DWithin on the GiST-indexed generated column, distance in metres on the
    /// spheroid). One row per office: DISTINCT ON keeps its nearest branch.
    /// </summary>
    private async Task<Dictionary<Guid, NearestBranchRow>> NearestBranchesAsync(
        double latitude, double longitude, double radiusKm, CancellationToken ct)
    {
        var radiusMeters = radiusKm * 1000d;
        var rows = await _db.Database.SqlQuery<NearestBranchRow>($$"""
            SELECT n."AgencyId", n."BranchName", n."DistanceMeters"
            FROM (
                SELECT DISTINCT ON (b."AgencyId")
                       b."AgencyId" AS "AgencyId",
                       b."Name" AS "BranchName",
                       ST_Distance(b."GeoLocation", ST_SetSRID(ST_MakePoint({{longitude}}, {{latitude}}), 4326)::geography) AS "DistanceMeters"
                FROM "AgencyBranches" b
                WHERE NOT b."IsDeleted"
                  AND b."GeoLocation" IS NOT NULL
                  AND ST_DWithin(b."GeoLocation", ST_SetSRID(ST_MakePoint({{longitude}}, {{latitude}}), 4326)::geography, {{radiusMeters}})
                ORDER BY b."AgencyId", "DistanceMeters"
            ) n
            -- Past the cap, the nearest offices are the ones kept, not the lowest ids.
            ORDER BY n."DistanceMeters", n."AgencyId"
            LIMIT {{NearbyCandidateCap}}
            """).ToListAsync(ct);
        return rows.ToDictionary(r => r.AgencyId);
    }

    /// <summary>Nearest first: the matching ids are ordered by distance in memory (bounded by the candidate cap),
    /// then only the page's offices are projected.</summary>
    private static async Task<PagedResult<AgencyDirectoryItemDto>> NearestPageAsync(
        IQueryable<Row> rows, Dictionary<Guid, NearestBranchRow> nearest, AgencyDirectoryFilter filter, CancellationToken ct)
    {
        var matching = await rows.Select(r => r.Agency.Id).ToListAsync(ct);
        var pageIds = matching
            .OrderBy(id => nearest[id].DistanceMeters)
            .ThenBy(id => id)
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToList();

        var items = pageIds.Count == 0
            ? new List<AgencyDirectoryItemDto>()
            : await Project(rows.Where(r => pageIds.Contains(r.Agency.Id))).ToListAsync(ct);

        return new PagedResult<AgencyDirectoryItemDto>
        {
            Items = items
                .Select(item => WithDistance(item, nearest))
                .OrderBy(item => item.DistanceMeters)
                .ThenBy(item => item.Id)
                .ToList(),
            TotalCount = matching.Count,
            Page = filter.Page,
            PageSize = filter.PageSize,
        };
    }

    private static AgencyDirectoryItemDto WithDistance(AgencyDirectoryItemDto item, Dictionary<Guid, NearestBranchRow> nearest)
        => nearest.TryGetValue(item.Id, out var branch)
            ? item with { DistanceMeters = Math.Round(branch.DistanceMeters), NearestBranchName = branch.BranchName }
            : item;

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
                return agencies.Where(a => OfficeListingRules.LiveShortStays(_db).Any(l => l.AgencyId == a.Id));

            case AgencyDirectoryDeal.Investment:
                // The office that OFFERS the project (the same attribution as the count), whoever owns the property.
                return agencies.Where(a => OfficeListingRules.LiveInvestments(_db).Any(i =>
                    i.OfferingAgencyId == a.Id
                    && (propertyTypeId == null
                        || _db.Properties.Any(p => p.Id == i.PropertyId && p.PropertyTypeId == propertyTypeId))));

            case null when propertyTypeId is null:
                return agencies;
        }

        var listingTypes = deal switch
        {
            AgencyDirectoryDeal.Sale => new[] { ListingType.ForSale, ListingType.ForRentAndSale },
            AgencyDirectoryDeal.Rent => new[] { ListingType.ForRent, ListingType.ForRentAndSale },
            _ => null,
        };

        return agencies.Where(a => OfficeListingRules.LiveProperties(_db, nowUtc).Any(p =>
            p.AgencyId == a.Id
            && (listingTypes == null || listingTypes.Contains(p.ListingType))
            && (propertyTypeId == null || p.PropertyTypeId == propertyTypeId)));
    }

    private sealed class PlaceRow
    {
        public Guid AgencyId { get; init; }
        public int? GovernorateId { get; init; }
        public int? DistrictId { get; init; }
        public int? NeighborhoodId { get; init; }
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

        // Every place an office is in: its own address and each branch, one row per (office, place) pair so an
        // office with two branches in one district counts once there.
        var places = listed
            .Select(a => new PlaceRow { AgencyId = a.Id, GovernorateId = a.GovernorateId, DistrictId = a.DistrictId, NeighborhoodId = a.NeighborhoodId })
            .Concat(
                from b in _db.AgencyBranches.AsNoTracking()
                join a in listed on b.AgencyId equals a.Id
                select new PlaceRow { AgencyId = b.AgencyId, GovernorateId = b.GovernorateId, DistrictId = b.DistrictId, NeighborhoodId = b.NeighborhoodId });

        var governorates = await places
            .Where(p => p.GovernorateId != null)
            .Select(p => new { p.AgencyId, Place = p.GovernorateId!.Value })
            .Distinct()
            .GroupBy(p => p.Place)
            .Select(g => new FacetRow { Id = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var districts = governorateId is { } gid
            ? await places
                .Where(p => p.GovernorateId == gid && p.DistrictId != null)
                .Select(p => new { p.AgencyId, Place = p.DistrictId!.Value })
                .Distinct()
                .GroupBy(p => p.Place)
                .Select(g => new FacetRow { Id = g.Key, Count = g.Count() })
                .ToListAsync(ct)
            : new List<FacetRow>();

        var neighborhoods = districtId is { } did
            ? await places
                .Where(p => p.DistrictId == did && p.NeighborhoodId != null)
                .Select(p => new { p.AgencyId, Place = p.NeighborhoodId!.Value })
                .Distinct()
                .GroupBy(p => p.Place)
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
                r.RatingCount,
                r.IsFoundingOffice))
            .FirstOrDefaultAsync(ct);

    public Task<bool> IsFoundingOfficeAsync(Guid agencyId, CancellationToken ct = default)
        => _db.FoundingOfficeBadges.AsNoTracking()
            .AnyAsync(b => b.AgencyId == agencyId && b.Status == FoundingOfficeBadgeStatus.Active, ct);

    public async Task<IReadOnlyList<AgencyBranchDto>> GetBranchesAsync(Guid agencyId, CancellationToken ct = default)
        => await _db.AgencyBranches.AsNoTracking()
            .Where(b => b.AgencyId == agencyId)
            .OrderByDescending(b => b.IsMain)
            .ThenBy(b => b.CreatedAt)
            .ThenBy(b => b.Id)
            .Select(b => new AgencyBranchDto(
                b.Id, b.Name, b.IsMain, b.GovernorateId, b.DistrictId, b.NeighborhoodId,
                b.Address, b.ContactPhone, b.Latitude, b.Longitude))
            .ToListAsync(ct);

    public async Task<AgencyMapResultDto> GetMapMarkersAsync(
        double minLat, double minLng, double maxLat, double maxLng, bool verifiedOnly, int limit, CancellationToken ct = default)
    {
        var listed = Listed(DateTime.UtcNow);
        if (verifiedOnly)
            listed = listed.Where(a => a.VerificationStatus == AgencyVerificationStatus.Verified);

        decimal south = (decimal)minLat, north = (decimal)maxLat, west = (decimal)minLng, east = (decimal)maxLng;

        var markers = await (
                from b in _db.AgencyBranches.AsNoTracking()
                join a in listed on b.AgencyId equals a.Id
                where b.Latitude != null && b.Longitude != null
                      && b.Latitude >= south && b.Latitude <= north
                      && b.Longitude >= west && b.Longitude <= east
                orderby b.IsMain descending, a.CreatedAt, b.CreatedAt, b.Id
                select new AgencyMapMarkerDto(
                    a.Id, a.Slug, a.Name, a.LogoUrl,
                    a.VerificationStatus == AgencyVerificationStatus.Verified,
                    b.Id, b.Name, b.IsMain, b.Latitude!.Value, b.Longitude!.Value))
            .Take(limit + 1)
            .ToListAsync(ct);

        var truncated = markers.Count > limit;
        return new AgencyMapResultDto(truncated ? markers.Take(limit).ToList() : markers, truncated);
    }

    public async Task<OfficeListingCountsDto> GetListingCountsAsync(Guid agencyId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var counts = await WithStats(_db.Agencies.AsNoTracking().Where(a => a.Id == agencyId), now)
            .Select(r => new OfficeListingCountsDto(r.SaleCount, r.RentCount, r.SaleAndRentCount, r.ShortStayCount, r.InvestmentCount))
            .FirstOrDefaultAsync(ct);
        return counts ?? new OfficeListingCountsDto(0, 0, 0, 0, 0);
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
               row.SaleCount + row.RentCount + row.SaleAndRentCount + row.ShortStayCount + row.InvestmentCount,
               row.Agency.CreatedAt,
               _db.FoundingOfficeBadges.Where(b => b.AgencyId == row.Agency.Id)
                   .Select(b => (FoundingOfficeBadgeStatus?)b.Status).FirstOrDefault());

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
