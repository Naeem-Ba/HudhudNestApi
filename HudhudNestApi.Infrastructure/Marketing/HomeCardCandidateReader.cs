using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Npgsql;
using HudhudNestApi.Application.Listings.Currencies;
using HudhudNestApi.Application.Marketing.HomeCards;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Repositories;

namespace HudhudNestApi.Infrastructure.Marketing;

/// <summary>
/// Reads the listings the home engine scores. Ordering by distance happens in PostGIS (the GiST index on the public point,
/// Properties.PublicGeoLocation, nearest-first with a LIMIT), so the cost is bounded by the limit and not by the number of
/// listings. Coordinates never leave this class: the engine only gets a distance.
/// </summary>
public sealed class HomeCardCandidateReader : IHomeCardCandidateReader
{
    // How many featured listings are read on top of the nearest ones, so a paid listing in the right governorate is
    // considered even when 100+ ordinary listings are closer to the point.
    private const int FeaturedExtra = 40;

    private static readonly TimeSpan CentreCacheFor = TimeSpan.FromHours(1);

    private readonly AppDbContext _db;
    private readonly IMemoryCache _memory;

    public HomeCardCandidateReader(AppDbContext db, IMemoryCache memory)
    {
        _db = db;
        _memory = memory;
    }

    public async Task<(double Latitude, double Longitude)?> ResolveCenterAsync(HomeArea area, CancellationToken ct = default)
    {
        if (area.HasPoint)
            return (area.Latitude!.Value, area.Longitude!.Value);

        if (!area.HasPlace)
            return null;

        var key = string.Create(CultureInfo.InvariantCulture,
            $"homecards:centre:{area.LocationId}:{area.NeighborhoodId}:{area.DistrictId}:{area.GovernorateId}");
        if (_memory.TryGetValue(key, out (double, double)? hit))
            return hit;

        var centre = await FindCentreAsync(area, ct);
        // A miss is cached too (as null): an area with nothing on the map must not be searched again on every request.
        _memory.Set(key, centre, CentreCacheFor);
        return centre;
    }

    private async Task<(double, double)?> FindCentreAsync(HomeArea area, CancellationToken ct)
    {
        // 1. The catalogue's own coordinates, most specific place first.
        if (area.LocationId is { } locationId)
        {
            var own = await CataloguePoint(_db.Locations.Where(l => l.Id == locationId), ct);
            if (own is not null) return own;
        }
        if (area.NeighborhoodId is { } nb)
        {
            var own = await CataloguePoint(_db.Locations.Where(l => l.LegacyNeighborhoodId == nb), ct);
            if (own is not null) return own;
        }
        if (area.DistrictId is { } d)
        {
            var own = await CataloguePoint(_db.Locations.Where(l => l.LegacyDistrictId == d && l.LegacyNeighborhoodId == null), ct);
            if (own is not null) return own;
        }
        if (area.GovernorateId is { } g)
        {
            var own = await CataloguePoint(
                _db.Locations.Where(l => l.LegacyGovernorateId == g && l.LegacyDistrictId == null && l.LegacyNeighborhoodId == null), ct);
            if (own is not null) return own;
        }

        // 2. The middle of the area's own on-market listings (a centroid of PUBLIC listing coordinates, nothing private).
        var now = DateTime.UtcNow;
        var listings = _db.Properties.AsNoTracking().Where(Property.OnMarket(now))
            .Where(p => p.Latitude != null && p.Longitude != null);
        if (area.NeighborhoodId is { } nb2)
            listings = listings.Where(p => p.NeighborhoodId == nb2);
        else if (area.DistrictId is { } d2)
            listings = listings.Where(p => p.DistrictId == d2);
        else if (area.GovernorateId is { } g2)
            listings = listings.Where(p => p.GovernorateId == g2);
        else
            return null;

        // R-04: the average is taken over the PUBLIC points (cell centres for hidden listings), so an area holding a single
        // hidden listing does not get the exact spot of that listing as its centre. Same snapping as PropertyMapReader.
        const decimal cell = LocationPrivacy.CellDegrees;
        const decimal halfCell = cell / 2m;
        var average = await listings.GroupBy(_ => 1)
            .Select(x => new
            {
                Lat = x.Average(p => (p.HideExactLocation || p.AgencyId == null)
                    ? Math.Floor(p.Latitude!.Value / cell) * cell + halfCell : p.Latitude!.Value),
                Lng = x.Average(p => (p.HideExactLocation || p.AgencyId == null)
                    ? Math.Floor(p.Longitude!.Value / cell) * cell + halfCell : p.Longitude!.Value),
                Count = x.Count()
            })
            .FirstOrDefaultAsync(ct);
        return average is null ? null : ((double)average.Lat, (double)average.Lng);
    }

    private static async Task<(double, double)?> CataloguePoint(IQueryable<Location> query, CancellationToken ct)
    {
        var row = await query.AsNoTracking()
            .Where(l => l.Latitude != null && l.Longitude != null && l.IsActive && !l.IsArchived)
            .Select(l => new { l.Latitude, l.Longitude })
            .FirstOrDefaultAsync(ct);
        return row is null ? null : ((double)row.Latitude!.Value, (double)row.Longitude!.Value);
    }

    public async Task<int?> ResolveGovernorateAsync(HomeArea area, CancellationToken ct = default)
    {
        if (area.GovernorateId is { } known)
            return known;

        if (area.NeighborhoodId is { } nb)
        {
            return await _db.Neighborhoods.AsNoTracking().Where(n => n.Id == nb)
                .Select(n => (int?)n.District!.GovernorateId).FirstOrDefaultAsync(ct);
        }

        if (area.DistrictId is { } d)
        {
            return await _db.Districts.AsNoTracking().Where(x => x.Id == d)
                .Select(x => (int?)x.GovernorateId).FirstOrDefaultAsync(ct);
        }

        if (area.LocationId is { } locationId)
        {
            var path = await _db.Locations.AsNoTracking().Where(l => l.Id == locationId).Select(l => l.Path).FirstOrDefaultAsync(ct);
            if (path is null)
                return null;

            var ids = path.Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(part => int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : (int?)null)
                .Where(id => id is not null).Select(id => id!.Value).ToArray();
            return await _db.Locations.AsNoTracking()
                .Where(l => ids.Contains(l.Id) && l.Type == LocationType.Governorate)
                .Select(l => l.LegacyGovernorateId).FirstOrDefaultAsync(ct);
        }

        return null;
    }

    public async Task<IReadOnlyList<HomeCandidate>> ReadAsync(
        HomeInterest interest, (double Latitude, double Longitude)? center, int limit, CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, 500);
        var c = interest.Criteria;

        // Hard gates only for the two things that define WHAT the visitor wants: a rental is never offered to a buyer and a
        // villa never to someone who asked for a shop. Everything else (price, rooms, area, floor) is scored, not excluded.
        var listingType = c.ListingType?.ToString();
        var propertyTypeId = c.PropertyTypeId;

        const string where = """
            p."IsDeleted" = FALSE
            AND p."IsPublished" = TRUE
            AND p."Status" IN ('Available', 'Reserved')
            AND (p."ExpiresAt" IS NULL OR p."ExpiresAt" > now())
            AND (@listingType IS NULL
                 OR p."ListingType" = @listingType
                 OR (@listingType <> 'ForRentAndSale' AND p."ListingType" = 'ForRentAndSale'))
            AND (@propertyTypeId IS NULL OR p."PropertyTypeId" IS NULL OR p."PropertyTypeId" = @propertyTypeId)
            """;

        const string columns = """
            p."Id", p."Title", p."ListingType", p."PropertyTypeId", p."GovernorateId", p."DistrictId", p."NeighborhoodId",
            p."ColdRent", p."WarmRent", p."PurchasePrice", p."CurrencyCode", p."Rooms", p."Area", p."Floor",
            (p."IsFeatured" AND p."FeaturedUntil" IS NOT NULL AND p."FeaturedUntil" > now()) AS "IsFeatured",
            COALESCE(p."RenewedAt", p."PublishedAt", p."CreatedAt") AS "ActivityAt",
            img."Url" AS "MainImageUrl",
            """;

        const string image = """
            LEFT JOIN LATERAL (
                SELECT pi."Url" FROM "PropertyImages" pi
                WHERE pi."PropertyId" = p."Id" AND pi."IsDeleted" = FALSE
                ORDER BY pi."IsMain" DESC, pi."SortOrder" ASC, pi."CreatedAt" ASC
                LIMIT 1
            ) img ON TRUE
            """;

        var rows = new List<Row>();
        if (center is { } point)
        {
            // Nearest first, bounded by the limit: the GiST index answers this without touching the rest.
            // R-04: on "PublicGeoLocation" (the centre of the public cell for a listing whose exact spot is hidden),
            // because the distance decides which cards are shown and in what order.
            var nearest = $"""
                SELECT {columns}
                       ST_Distance(p."PublicGeoLocation", ST_SetSRID(ST_MakePoint(@lng, @lat), 4326)::geography) AS "DistanceMeters"
                FROM "Properties" p
                {image}
                WHERE {where} AND p."PublicGeoLocation" IS NOT NULL
                ORDER BY p."PublicGeoLocation" <-> ST_SetSRID(ST_MakePoint(@lng, @lat), 4326)::geography
                LIMIT @limit
                """;
            rows.AddRange(await Query(nearest, point.Latitude, point.Longitude, listingType, propertyTypeId, interest.Area.GovernorateId, limit, ct));

            var featured = $"""
                SELECT {columns}
                       ST_Distance(p."PublicGeoLocation", ST_SetSRID(ST_MakePoint(@lng, @lat), 4326)::geography) AS "DistanceMeters"
                FROM "Properties" p
                {image}
                WHERE {where} AND p."PublicGeoLocation" IS NOT NULL
                  AND p."IsFeatured" AND p."FeaturedUntil" IS NOT NULL AND p."FeaturedUntil" > now()
                ORDER BY p."PublicGeoLocation" <-> ST_SetSRID(ST_MakePoint(@lng, @lat), 4326)::geography
                LIMIT @limit
                """;
            rows.AddRange(await Query(featured, point.Latitude, point.Longitude, listingType, propertyTypeId, interest.Area.GovernorateId, FeaturedExtra, ct));
        }
        else
        {
            // No place is known: the newest listings, the visitor's governorate (when only that is known) first.
            var general = $"""
                SELECT {columns}
                       NULL::double precision AS "DistanceMeters"
                FROM "Properties" p
                {image}
                WHERE {where}
                ORDER BY (p."GovernorateId" IS NOT DISTINCT FROM @governorateId AND @governorateId IS NOT NULL) DESC,
                         (p."IsFeatured" AND p."FeaturedUntil" IS NOT NULL AND p."FeaturedUntil" > now()) DESC,
                         COALESCE(p."RenewedAt", p."PublishedAt", p."CreatedAt") DESC
                LIMIT @limit
                """;
            rows.AddRange(await Query(general, null, null, listingType, propertyTypeId, interest.Area.GovernorateId, limit, ct));
        }

        return rows.DistinctBy(r => r.Id).Select(r => new HomeCandidate(
            r.Id, r.Title, r.ListingType, r.PropertyTypeId, r.GovernorateId, r.DistrictId, r.NeighborhoodId,
            r.ColdRent, r.WarmRent, r.PurchasePrice, r.CurrencyCode, r.Rooms, r.Area, r.Floor, r.IsFeatured,
            DateTime.SpecifyKind(r.ActivityAt, DateTimeKind.Utc), r.MainImageUrl, r.DistanceMeters)).ToList();
    }

    private async Task<List<Row>> Query(
        string sql, double? lat, double? lng, string? listingType, int? propertyTypeId, int? governorateId, int limit, CancellationToken ct)
    {
        var parameters = new List<NpgsqlParameter>
        {
            new("listingType", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)listingType ?? DBNull.Value },
            new("propertyTypeId", NpgsqlTypes.NpgsqlDbType.Integer) { Value = (object?)propertyTypeId ?? DBNull.Value },
            new("limit", NpgsqlTypes.NpgsqlDbType.Integer) { Value = limit }
        };
        if (sql.Contains("@lat", StringComparison.Ordinal))
        {
            parameters.Add(new NpgsqlParameter("lat", NpgsqlTypes.NpgsqlDbType.Double) { Value = lat!.Value });
            parameters.Add(new NpgsqlParameter("lng", NpgsqlTypes.NpgsqlDbType.Double) { Value = lng!.Value });
        }
        if (sql.Contains("@governorateId", StringComparison.Ordinal))
            parameters.Add(new NpgsqlParameter("governorateId", NpgsqlTypes.NpgsqlDbType.Integer) { Value = (object?)governorateId ?? DBNull.Value });

        return await _db.Database.SqlQueryRaw<Row>(sql, parameters.Cast<object>().ToArray()).ToListAsync(ct);
    }

    public Task<CurrencyRates> LoadRatesAsync(CancellationToken ct = default)
        => PropertyRepository.LoadCurrencyRatesAsync(_db, ct);

    public async Task<int?> GetHomeGovernorateAsync(Guid userId, CancellationToken ct = default)
        => await _db.UserAccounts.AsNoTracking().Where(u => u.Id == userId).Select(u => u.HomeGovernorateId).FirstOrDefaultAsync(ct);

    /// <summary>Row shape of the raw statements (property names are the column aliases).</summary>
    private sealed class Row
    {
        public Guid Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public string ListingType { get; set; } = string.Empty;
        public int? PropertyTypeId { get; set; }
        public int? GovernorateId { get; set; }
        public int? DistrictId { get; set; }
        public int? NeighborhoodId { get; set; }
        public decimal? ColdRent { get; set; }
        public decimal? WarmRent { get; set; }
        public decimal? PurchasePrice { get; set; }
        public string CurrencyCode { get; set; } = string.Empty;
        public int? Rooms { get; set; }
        public decimal? Area { get; set; }
        public int? Floor { get; set; }
        public bool IsFeatured { get; set; }
        public DateTime ActivityAt { get; set; }
        public string? MainImageUrl { get; set; }
        public double? DistanceMeters { get; set; }
    }
}
