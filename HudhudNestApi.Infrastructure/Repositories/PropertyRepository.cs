using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Application.Listings.DTOs;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Application.Listings.Currencies;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Domain.Listings.Enums;
using HudhudNestApi.Application.Common.Paging;
using HudhudNestApi.Application.Properties.Ranking;
using Microsoft.Extensions.Options;

namespace HudhudNestApi.Infrastructure.Repositories;

public sealed class PropertyRepository : IPropertyRepository
{
    private readonly AppDbContext _db;
    private readonly int _maxFeaturedPerPage;

    public PropertyRepository(AppDbContext db, IOptions<ListingRankingOptions>? ranking = null)
    {
        _db = db;
        _maxFeaturedPerPage = ranking?.Value.MaxFeaturedPerPage ?? FeaturedPageLayout.DefaultMaxFeaturedPerPage;
    }

    public async Task AddAsync(Property property, CancellationToken ct = default)
    {
        await _db.Properties.AddAsync(property, ct);
    }

    public async Task<Property?> GetByIdAsync(Guid id, CancellationToken ct = default)
    {
        return await _db.Properties
            .FirstOrDefaultAsync(p => p.Id == id, ct);
    }

    public async Task<Property?> GetByIdWithDetailsAsync(Guid id, CancellationToken ct = default)
    {
        return await _db.Properties
            .Include(p => p.Owner)
            .Include(p => p.Images)
            .Include(p => p.PropertyAmenities)
                .ThenInclude(pa => pa.Amenity)
            .Include(p => p.PropertyType)
            .Include(p => p.Governorate)
            .FirstOrDefaultAsync(p => p.Id == id, ct);
    }

    public async Task<Property?> GetPublishedByIdWithDetailsAsync(
    Guid id,
    CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;

        return await _db.Properties
            .AsNoTracking()
            .AsSplitQuery()
            .Include(property => property.Owner)
            .Include(property => property.Images.Where(image => !image.IsDeleted))
            .Include(property => property.PropertyAmenities)
                .ThenInclude(propertyAmenity => propertyAmenity.Amenity)
            // Phase 1 audit F-6: SocialDistribution's content generation (BuildFacts /
            // SocialMediaAssetGenerator.BuildLocation) reads PropertyType/Governorate — without
            // these, every generated caption fell back to "عقار ... في سوريا" for every listing.
            .Include(property => property.PropertyType)
            .Include(property => property.Governorate)
            .Where(property => property.Id == id)
            .Where(Property.PubliclyViewable(now))
            .FirstOrDefaultAsync(ct);
    }
    public async Task<PagedResult<Property>> GetPagedAsync(
        PropertyFilterDto filter,
        CancellationToken ct = default)
        => (await GetPagedWithViewCountsAsync(filter, ct)).Page;

    public async Task<(PagedResult<Property> Page, IReadOnlyDictionary<Guid, long> ViewCounts)> GetPagedWithViewCountsAsync(
        PropertyFilterDto filter,
        CancellationToken ct = default)
    {
        var query = _db.Properties
            .AsNoTracking()
            .AsQueryable();

        var rates = NeedsCurrencyRates(filter)
            ? await LoadCurrencyRatesAsync(_db, ct)
            : CurrencyRates.Empty;

        var locationFallback = await ResolveLocationFallbackAsync(_db, filter, ct);

        // "Highest / lowest available floor": read the extreme once (one aggregate, the same filters), then ask the page
        // statements for that one floor. Left inside ApplyFilter the extreme is a subquery that every statement of the
        // page (count, featured leg, ordinary leg) would compute again over the whole filtered set.
        if (filter.FloorMode is { } floorMode)
        {
            var extreme = await ResolveFloorExtremeAsync(_db, filter, floorMode, locationFallback, rates, ct);
            if (extreme is null)
                return (new PagedResult<Property>
                {
                    Items = [],
                    TotalCount = 0,
                    Page = Math.Max(filter.Page, 1),
                    PageSize = Math.Clamp(filter.PageSize, 1, 100)
                }, new Dictionary<Guid, long>());

            filter = CloneWithFloorRange(filter, extreme.Value);
        }

        query = ApplyFilter(query, filter, locationFallback, rates);
        // With two or more typed words, listings that satisfy more of them come first (default order only).
        var relevance = PropertyKeywordSearch.Relevance(
            SearchTextNormalizer.QueryWords(filter.SearchTerm), locationFallback?.KeywordPlacePaths);

        var page = Math.Max(filter.Page, 1);
        var pageSize = Math.Clamp(filter.PageSize, 1, 100);

        int totalCount;
        List<(Guid Id, long Views)> pageRows;
        if (UsesTieredDefaultOrder(filter))
        {
            (totalCount, pageRows) = await GetTieredPageAsync(query, filter, page, pageSize, relevance, ct);
        }
        else
        {
            // -- Count (before pagination) -------------------------
            totalCount = await query.CountAsync(ct);

            // -- Sort + paginate on ids only -----------------------
            // An explicit sort (price, area, oldest first) is a computed or column order, so
            // PostgreSQL reads and sorts every matching row. Sorting whole entities (~4.7 KB per
            // row, Description included) made that several times slower than sorting just the
            // ids, so the page window is chosen on ids and the entities are loaded afterwards.
            // Sorting by Id last keeps pages stable when sort keys tie. The view totals ride on
            // this same statement (a correlated lookup on the page window only) rather than a
            // fourth command: the list endpoint's query-count budget is 3.
            pageRows = (await ApplySort(query, filter, DateTime.UtcNow, rates)
                .ThenBy(p => p.Id)
                .SkipPage(page, pageSize)
                .Take(pageSize)
                .Select(p => new
                {
                    p.Id,
                    Views = _db.ListingViewCounters
                        .Where(c => c.Kind == ListingKind.Property && c.ListingId == p.Id)
                        .Select(c => (long?)c.ViewCount)
                        .FirstOrDefault()
                })
                .ToListAsync(ct))
                .Select(r => (r.Id, r.Views ?? 0L))
                .ToList();
        }

        var pageIds = pageRows.Select(r => r.Id).ToList();
        var viewCounts = pageRows.ToDictionary(r => r.Id, r => r.Views);

        var items = new List<Property>(pageIds.Count);
        if (pageIds.Count > 0)
        {
            var loaded = await _db.Properties
                .AsNoTracking()
                .Include(p => p.Owner)
                .Include(p => p.Images.Where(i => i.IsMain))
                .Where(p => pageIds.Contains(p.Id))
                .ToListAsync(ct);

            var position = new Dictionary<Guid, int>(pageIds.Count);
            for (var i = 0; i < pageIds.Count; i++)
                position[pageIds[i]] = i;

            loaded.Sort((a, b) => position[a.Id].CompareTo(position[b.Id]));
            items = loaded;
        }

        return (new PagedResult<Property>
        {
            Items = items,
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize
        }, viewCounts);
    }

    /// <summary>
    /// The default list: newest first, with the currently featured listings first. Explicit
    /// sorts (price, area, oldest first) keep <see cref="ApplySort"/>; this is the order the
    /// home page and the plain /properties list use. Mirrors the branches of ApplySort that end
    /// in "featured first, then newest".
    /// </summary>
    public static bool UsesTieredDefaultOrder(PropertyFilterDto filter)
    {
        if (string.Equals(filter.SortBy, PriceSortKey, StringComparison.OrdinalIgnoreCase) &&
            filter.ListingType is ListingType.ForSale or ListingType.ForRent)
            return false;

        return filter.SortBy?.ToLowerInvariant() switch
        {
            "purchaseprice" or "coldrent" or "area" => false,
            "createdat" => filter.SortDescending,
            _ => true
        };
    }

    private sealed class RankedRow
    {
        public Guid Id { get; set; }
        public int Rank { get; set; }
        /// <summary>How many typed keywords the listing satisfies (0 when there is nothing to rank by).</summary>
        public int Relevance { get; set; }
        public DateTime CreatedAt { get; set; }
    }

    /// <summary>The projection of one leg of the tiered page, with the keyword relevance written into the same statement.</summary>
    private static Expression<Func<Property, RankedRow>> RankedProjection(
        Expression<Func<Property, int>> rank, Expression<Func<Property, int>>? relevance)
    {
        var p = Expression.Parameter(typeof(Property), "p");
        return Expression.Lambda<Func<Property, RankedRow>>(
            Expression.MemberInit(
                Expression.New(typeof(RankedRow)),
                Expression.Bind(typeof(RankedRow).GetProperty(nameof(RankedRow.Id))!, Expression.Property(p, nameof(Property.Id))),
                Expression.Bind(typeof(RankedRow).GetProperty(nameof(RankedRow.Rank))!, PropertyKeywordSearch.Inline(rank, p)),
                Expression.Bind(typeof(RankedRow).GetProperty(nameof(RankedRow.Relevance))!,
                    relevance is null ? Expression.Constant(0) : PropertyKeywordSearch.Inline(relevance, p)),
                Expression.Bind(typeof(RankedRow).GetProperty(nameof(RankedRow.CreatedAt))!, Expression.Property(p, nameof(Property.CreatedAt)))),
            p);
    }

    /// <summary>
    /// Three tiers, never a sort of the whole table: (0) featured listings in one of the caller's
    /// interest governorates, (1) the other featured listings, (2) everything else; newest first
    /// inside each. A page takes a few featured listings (<see cref="FeaturedPageLayout"/>) and
    /// fills the rest with ordinary ones, so each side is read as "skip, take" on its own
    /// newest-first order. The featured side is a small set and the ordinary side walks
    /// IX_Properties_CreatedAt, so the cost follows the page, not the table (the old single
    /// ORDER BY on a featured-now expression read and sorted every row: QA Phase 18, D16).
    ///
    /// Commands: one aggregate (total and featured count), one for the page ids with their view
    /// totals, and the caller's entity load: still the endpoint's budget of three.
    /// </summary>
    private async Task<(int TotalCount, List<(Guid Id, long Views)> Rows)> GetTieredPageAsync(
        IQueryable<Property> query,
        PropertyFilterDto filter,
        int page,
        int pageSize,
        Expression<Func<Property, int>>? relevance,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var currentlyFeatured = Property.CurrentlyFeatured(now);

        var counts = await query
            .GroupBy(_ => 1)
            .Select(g => new { Total = g.Count(), Featured = g.Count(p => p.IsFeatured && p.FeaturedUntil != null && p.FeaturedUntil > now) })
            .FirstOrDefaultAsync(ct);
        var total = counts?.Total ?? 0;
        var featuredCount = counts?.Featured ?? 0;
        if (total == 0)
            return (0, []);

        var slice = FeaturedPageLayout.Plan(page, pageSize, featuredCount, total - featuredCount, _maxFeaturedPerPage);
        var interest = filter.ParseInterestGovernorateIds().ToArray();

        // Both legs are always part of the statement, even when one takes nothing (LIMIT 0 costs
        // nothing): the view-count lookup then sits in the outer SELECT over the union, so it
        // runs for the page's rows only. Left inside a single leg it ran for every row the
        // OFFSET skips (2,821 lookups for page 141).
        Expression<Func<Property, int>> featuredRank =
            p => p.GovernorateId != null && interest.Contains(p.GovernorateId.Value) ? 0 : 1;

        // Inside a tier the listing that satisfies more of the typed words comes first, then the newest. The
        // relevance order only exists for a keyword search of two or more words; otherwise the order is the old one.
        var featuredOrdered = query.Where(currentlyFeatured).OrderBy(featuredRank);
        var featuredLeg = (relevance is null ? featuredOrdered : featuredOrdered.ThenByDescending(relevance))
            .ThenByDescending(p => p.CreatedAt)
            .ThenBy(p => p.Id)
            .Skip(slice.FeaturedSkip)
            .Take(slice.FeaturedTake)
            .Select(RankedProjection(featuredRank, relevance));

        var ordinaryQuery = query.Where(p => !(p.IsFeatured && p.FeaturedUntil != null && p.FeaturedUntil > now));
        var ordinaryLeg = (relevance is null
                ? ordinaryQuery.OrderByDescending(p => p.CreatedAt)
                : ordinaryQuery.OrderByDescending(relevance).ThenByDescending(p => p.CreatedAt))
            .ThenBy(p => p.Id)
            .Skip(slice.OrdinarySkip)
            .Take(slice.OrdinaryTake)
            .Select(RankedProjection(p => 2, relevance));

        var legs = featuredLeg.Concat(ordinaryLeg);

        var rows = await legs
            .Select(r => new
            {
                r.Id,
                r.Rank,
                r.Relevance,
                r.CreatedAt,
                Views = _db.ListingViewCounters
                    .Where(c => c.Kind == ListingKind.Property && c.ListingId == r.Id)
                    .Select(c => (long?)c.ViewCount)
                    .FirstOrDefault()
            })
            .ToListAsync(ct);

        return (total, rows
            .OrderBy(r => r.Rank)
            .ThenByDescending(r => r.Relevance)
            .ThenByDescending(r => r.CreatedAt)
            .ThenBy(r => r.Id)
            .Select(r => (r.Id, r.Views ?? 0L))
            .ToList());
    }

    public async Task<IReadOnlyList<Property>> GetByOwnerAsync(
        Guid ownerId,
        CancellationToken ct = default)
    {
        return await _db.Properties
            .AsNoTracking()
            .Where(p => p.OwnerId == ownerId)
            .Include(p => p.Images.Where(i => i.IsMain))
            .OrderByDescending(p => p.CreatedAt)
            .ToListAsync(ct);
    }

    public async Task<bool> ExistsAsync(Guid id, CancellationToken ct = default)
    {
        return await _db.Properties.AnyAsync(p => p.Id == id, ct);
    }

    public async Task<bool> IsPubliclyVisibleAsync(Guid id, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;

        return await _db.Properties
            .AsNoTracking()
            .Where(property => property.Id == id)
            .Where(Property.PubliclyViewable(now))
            .AnyAsync(ct);
    }

    public async Task<(int SoldCount, int RentedCount)> GetDealCountsByOwnerAsync(
        Guid ownerId,
        CancellationToken ct = default)
    {
        // Two lightweight COUNT queries instead of pulling rows into memory —
        // this only ever needs to run against the public profile page, where
        // the owner can have hundreds of historical listings.
        var soldCount = await _db.Properties
            .AsNoTracking()
            .CountAsync(p => p.OwnerId == ownerId && p.Status == PropertyStatus.Sold, ct);

        var rentedCount = await _db.Properties
            .AsNoTracking()
            .CountAsync(p => p.OwnerId == ownerId && p.Status == PropertyStatus.Rented, ct);

        return (soldCount, rentedCount);
    }

    public async Task<int> CountActiveListingsByOwnerAsync(
        Guid ownerId,
        CancellationToken ct = default)
    {
        // Deleted listings are already excluded by the global query filter on Property
        // (AppDbContext: HasQueryFilter(e => !e.IsDeleted)), so only Expired needs an
        // explicit exclusion here — an expired listing in its grace window must not hold
        // the owner's single free slot hostage. Neither may a concluded deal (Sold/Rented):
        // it is kept for documentation indefinitely and is no longer an offer.
        return await _db.Properties
            .AsNoTracking()
            .CountAsync(
                p => p.OwnerId == ownerId &&
                     p.Status != PropertyStatus.Expired &&
                     p.Status != PropertyStatus.Sold &&
                     p.Status != PropertyStatus.Rented,
                ct);
    }

    public async Task<int> CountActiveListingsByAgencyAsync(
        Guid agencyId,
        CancellationToken ct = default)
    {
        // Mirrors CountActiveListingsByOwnerAsync's "active" definition, but pools every
        // member's listings under the agency instead of a single owner (RELEASE-BLOCKERS-AR.md
        // B-3). AgencyId is stamped on Property at creation time, so no join is needed.
        return await _db.Properties
            .AsNoTracking()
            .CountAsync(
                p => p.AgencyId == agencyId &&
                     p.Status != PropertyStatus.Expired &&
                     p.Status != PropertyStatus.Sold &&
                     p.Status != PropertyStatus.Rented,
                ct);
    }

    public async Task<IReadOnlyList<Property>> FindPotentialDuplicatesAsync(
        int neighborhoodId,
        ListingType listingType,
        decimal? price,
        decimal? area,
        decimal maxTolerancePercent,
        CancellationToken ct = default)
    {
        var query = _db.Properties
            .AsNoTracking()
            .Where(p =>
                p.NeighborhoodId == neighborhoodId &&
                p.ListingType == listingType &&
                p.IsPublished);

        // Price tolerance — uses the field relevant to the listing type, same rule
        // GetPagedAsync/ApplyFilter uses for price range filtering.
        if (price.HasValue && price.Value > 0)
        {
            var minPrice = price.Value * (1 - maxTolerancePercent / 100m);
            var maxPrice = price.Value * (1 + maxTolerancePercent / 100m);

            query = listingType switch
            {
                ListingType.ForRent => query.Where(p =>
                    (p.ColdRent >= minPrice && p.ColdRent <= maxPrice) ||
                    (p.WarmRent >= minPrice && p.WarmRent <= maxPrice)),
                ListingType.ForSale => query.Where(p =>
                    p.PurchasePrice >= minPrice && p.PurchasePrice <= maxPrice),
                _ => query.Where(p =>
                    (p.ColdRent >= minPrice && p.ColdRent <= maxPrice) ||
                    (p.WarmRent >= minPrice && p.WarmRent <= maxPrice) ||
                    (p.PurchasePrice >= minPrice && p.PurchasePrice <= maxPrice))
            };
        }

        if (area.HasValue && area.Value > 0)
        {
            var minArea = area.Value * (1 - maxTolerancePercent / 100m);
            var maxArea = area.Value * (1 + maxTolerancePercent / 100m);
            query = query.Where(p => p.Area >= minArea && p.Area <= maxArea);
        }

        return await query
            .OrderByDescending(p => p.CreatedAt)
            .Take(20) // Advisory check only — never needs to return more than a handful of candidates
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<decimal>> GetComparableListingPricesAsync(
        int? propertyTypeId,
        ListingType listingType,
        decimal? area,
        decimal areaTolerancePercent,
        int governorateId,
        int? districtId,
        int? neighborhoodId,
        CancellationToken ct = default)
    {
        var query = ApplyComparableListingsFilter(
            _db.Properties.AsNoTracking(),
            propertyTypeId,
            listingType,
            area,
            areaTolerancePercent,
            governorateId,
            districtId,
            neighborhoodId,
            DateTime.UtcNow);

        // Only the price field relevant to this listing type, resolved server-side — same
        // mapping ResolveComparablePrice (below) expresses for in-memory use, kept as its own
        // SQL-translatable expression here the same way Property.CurrentlyFeatured sits
        // alongside Property.IsCurrentlyFeatured: two expressions of one rule, deliberately
        // adjacent so drift between them is visible. ForRentAndSale prefers PurchasePrice (a
        // listing offered both ways is still, at heart, being sold) and falls back to
        // whichever rent field is set.
        IQueryable<decimal?> prices = listingType switch
        {
            ListingType.ForSale => query.Select(p => p.PurchasePrice),
            ListingType.ForRent => query.Select(p => p.ColdRent ?? p.WarmRent),
            _ => query.Select(p => p.PurchasePrice ?? p.ColdRent ?? p.WarmRent)
        };

        return await prices
            .Where(price => price != null && price > 0)
            .Select(price => price!.Value)
            .ToListAsync(ct);
    }

    /// <summary>
    /// The Valuation Fast Path's matching rules (Phase 3), extracted as a public/static
    /// IQueryable-in-IQueryable-out method — same reasoning as ApplyFilter/ApplySort above:
    /// it runs unchanged whether the source is EF Core's <c>_db.Properties</c> (real query,
    /// translated to SQL) or an in-memory <c>List&lt;Property&gt;.AsQueryable()</c> (LINQ-to-
    /// Objects), which is what lets the matching rules themselves be unit-tested with no
    /// database — see GetComparableListingsMatchingTests.
    ///
    /// Eligibility mirrors ApplyFilter's own "published and not expired" — fuller than
    /// FindPotentialDuplicatesAsync's IsPublished-only check, and what actually matches what
    /// shows up in real search results. GovernorateId is always applied, even alongside a
    /// more specific district/neighborhood match, as a defence against a Property row whose
    /// location columns don't actually agree (nothing currently enforces that they do).
    /// District/Neighborhood are mutually exclusive: Neighborhood only when given, District
    /// only when Neighborhood is absent — never both, and never a silent fallback from
    /// Neighborhood to District just because Neighborhood is set.
    /// </summary>
    public static IQueryable<Property> ApplyComparableListingsFilter(
        IQueryable<Property> query,
        int? propertyTypeId,
        ListingType listingType,
        decimal? area,
        decimal areaTolerancePercent,
        int governorateId,
        int? districtId,
        int? neighborhoodId,
        DateTime nowUtc)
    {
        query = query
            .Where(Property.OnMarket(nowUtc))
            .Where(p =>
                p.ListingType == listingType &&
                p.GovernorateId == governorateId);

        if (propertyTypeId.HasValue)
            query = query.Where(p => p.PropertyTypeId == propertyTypeId.Value);

        if (neighborhoodId.HasValue)
            query = query.Where(p => p.NeighborhoodId == neighborhoodId.Value);
        else if (districtId.HasValue)
            query = query.Where(p => p.DistrictId == districtId.Value);

        if (area is { } a && a > 0)
        {
            var minArea = a * (1 - areaTolerancePercent / 100m);
            var maxArea = a * (1 + areaTolerancePercent / 100m);
            query = query.Where(p => p.Area != null && p.Area >= minArea && p.Area <= maxArea);
        }

        return query;
    }

    /// <summary>
    /// In-memory twin of the price expression inside GetComparableListingPricesAsync — same
    /// rule, expressed as a plain C# method instead of a SQL-translatable expression, so it
    /// can run against ordinary in-memory Property objects in a unit test. Same mapping
    /// CheckPotentialDuplicatePropertyQueryHandler.GetComparablePrice uses for ForSale/ForRent.
    /// </summary>
    public static decimal? ResolveComparablePrice(Property property, ListingType listingType) =>
        listingType switch
        {
            ListingType.ForSale => property.PurchasePrice,
            ListingType.ForRent => property.ColdRent ?? property.WarmRent,
            _ => property.PurchasePrice ?? property.ColdRent ?? property.WarmRent
        };

    public void Update(Property property)
    {
        _db.Properties.Update(property);
    }

    public async Task SetAmenitiesAsync(Guid propertyId, IReadOnlyCollection<Guid> amenityIds, CancellationToken ct = default)
    {
        var wanted = amenityIds.ToHashSet();
        var current = await _db.PropertyAmenities
            .Where(pa => pa.PropertyId == propertyId)
            .ToListAsync(ct);

        _db.PropertyAmenities.RemoveRange(current.Where(pa => !wanted.Contains(pa.AmenityId)));

        var have = current.Select(pa => pa.AmenityId).ToHashSet();
        foreach (var amenityId in wanted.Where(id => !have.Contains(id)))
            _db.PropertyAmenities.Add(new PropertyAmenity { PropertyId = propertyId, AmenityId = amenityId });
    }

    public void Remove(Property property)
    {
        // Soft delete is handled in AppDbContext.SaveChangesAsync()
        // Calling Remove() here will be intercepted and converted to IsDeleted=true
        _db.Properties.Remove(property);
    }

    /// <summary>Names of the selected governorate/district, used to match legacy free-text locations.</summary>
    public sealed record LocationTextFallback(
        string? GovernorateNameAr, string? GovernorateNameEn,
        string? DistrictNameAr, string? DistrictNameEn,
        string? LocationPath = null,
        IReadOnlyList<string>? KeywordPlacePaths = null);

    /// <summary>
    /// Looks up the selected governorate/district names so <see cref="ApplyFilter"/> can also match
    /// legacy listings that have no structured location ids. Returns null when no structured
    /// location filter is set (no extra query).
    /// </summary>
    public static async Task<LocationTextFallback?> ResolveLocationFallbackAsync(
        AppDbContext db, PropertyFilterDto filter, CancellationToken ct = default)
    {
        // The catalog places the typed keywords name (any language): "Damascus" must also find a listing whose own
        // text says "دمشق" (search audit S03). One extra query, only when there are keywords.
        var keywords = SearchTextNormalizer.QueryWords(filter.SearchTerm);
        var keywordPlacePaths = keywords.Count > 0
            ? await PropertyKeywordSearch.ResolvePlacePathsAsync(db, keywords, ct)
            : null;

        if (!filter.GovernorateId.HasValue && !filter.DistrictId.HasValue && !filter.LocationId.HasValue)
            return keywordPlacePaths is { Count: > 0 }
                ? new LocationTextFallback(null, null, null, null, KeywordPlacePaths: keywordPlacePaths)
                : null;

        string? gAr = null, gEn = null, dAr = null, dEn = null, locationPath = null;

        // The place's path ("/1/5/9/") turns "inside this place" into one prefix test, whatever levels lie between.
        if (filter.LocationId is { } lid)
        {
            locationPath = await db.Locations.AsNoTracking()
                .Where(x => x.Id == lid && x.ApprovalStatus == HudhudNestApi.Domain.Lookups.Entities.LocationApprovalStatus.Approved)
                .Select(x => x.Path).FirstOrDefaultAsync(ct);
        }

        if (filter.GovernorateId is { } gid)
        {
            var g = await db.Governorates.AsNoTracking()
                .Where(x => x.Id == gid).Select(x => new { x.NameAr, x.NameEn })
                .FirstOrDefaultAsync(ct);
            gAr = g?.NameAr; gEn = g?.NameEn;
        }

        if (filter.DistrictId is { } did)
        {
            var d = await db.Districts.AsNoTracking()
                .Where(x => x.Id == did).Select(x => new { x.NameAr, x.NameEn })
                .FirstOrDefaultAsync(ct);
            dAr = d?.NameAr; dEn = d?.NameEn;
        }

        return new LocationTextFallback(gAr, gEn, dAr, dEn, locationPath, keywordPlacePaths);
    }

    /// <summary>
    /// Applies all PropertyFilterDto filter clauses to an IQueryable&lt;Property&gt;.
    /// Extracted out of GetPagedAsync (Phase-0 tech-debt cleanup) so the
    /// SavedSearchMatchHostedService can reuse the exact same search rules
    /// instead of re-implementing (and inevitably drifting from) them.
    /// Public/static and side-effect free — safe to call from other repositories/services.
    /// </summary>
    public static IQueryable<Property> ApplyFilter(
        IQueryable<Property> query,
        PropertyFilterDto filter,
        LocationTextFallback? locationFallback = null,
        CurrencyRates? rates = null)
    {
        // Keyword search. QA Phase 7 (P7-D05) made every word mandatory; the search audit of 2026-11-13 (S01) changed
        // that on the owner's order: ONE word is enough, so "شقة دمشق مفروشة" finds a listing that only says "دمشق".
        // Words are matched as parts of words in the title, description, street, landmark, city, region and the typed
        // district/neighborhood (after Arabic spelling variants are folded on both sides), or as the name of a catalog
        // place the listing is in, in any language (locationFallback.KeywordPlacePaths). A typed % or _ is literal.
        // Ranking by how many words match is done by the caller (GetTieredPageAsync).
        if (PropertyKeywordSearch.Eligible(
                SearchTextNormalizer.QueryWords(filter.SearchTerm), locationFallback?.KeywordPlacePaths) is { } keyword)
            query = query.Where(keyword);

        // A place typed as text is a filter: all of its words must be found.
        query = PropertyKeywordSearch.WhereAllWordsContained(query, SearchTextNormalizer.QueryWords(filter.PlaceText));

        if (!string.IsNullOrWhiteSpace(filter.CountryCode))
            query = query.Where(p => p.CountryCode == filter.CountryCode.ToUpperInvariant());

        if (!string.IsNullOrWhiteSpace(filter.City))
        {
            var cityPattern = $"%{SearchTextNormalizer.EscapeLike(filter.City.Trim())}%";
            query = query.Where(p => EF.Functions.ILike(p.City, cityPattern, "\\"));
        }

        if (!string.IsNullOrWhiteSpace(filter.Region))
        {
            var regionPattern = $"%{SearchTextNormalizer.EscapeLike(filter.Region.Trim())}%";
            query = query.Where(p => EF.Functions.ILike(p.Region!, regionPattern, "\\"));
        }

        // Structured location filters take precedence in matching accuracy over the
        // free-text City/Region filters above — callers may pass both, in which case
        // both are applied (AND'ed) since a client could combine a governorate filter
        // with an unrelated free-text refinement.
        //
        // Legacy listings (created before the structured location columns existed) carry NULL
        // GovernorateId/DistrictId and hold the place only as free text in City/Region/DistrictText.
        // When the caller resolved the selected lookup's names (see ResolveLocationFallbackAsync),
        // a NULL-id row still matches by exact (case-insensitive) name; a row that does have an id
        // is matched strictly by id, so a stale text value can never override a real id.
        if (filter.GovernorateId.HasValue)
        {
            var gid = filter.GovernorateId.Value;
            if (locationFallback?.GovernorateNameAr is { } gAr && locationFallback.GovernorateNameEn is { } gEn)
                query = query.Where(p => p.GovernorateId == gid ||
                    (p.GovernorateId == null &&
                     (EF.Functions.ILike(p.City, gAr) || EF.Functions.ILike(p.City, gEn))));
            else
                query = query.Where(p => p.GovernorateId == gid);
        }

        if (filter.DistrictId.HasValue)
        {
            var did = filter.DistrictId.Value;
            if (locationFallback?.DistrictNameAr is { } dAr && locationFallback.DistrictNameEn is { } dEn)
                query = query.Where(p => p.DistrictId == did ||
                    (p.DistrictId == null &&
                     (EF.Functions.ILike(p.Region!, dAr) || EF.Functions.ILike(p.Region!, dEn) ||
                      EF.Functions.ILike(p.DistrictText!, dAr) || EF.Functions.ILike(p.DistrictText!, dEn))));
            else
                query = query.Where(p => p.DistrictId == did);
        }

        if (filter.NeighborhoodId.HasValue)
            query = query.Where(p => p.NeighborhoodId == filter.NeighborhoodId.Value);

        if (filter.LocationId.HasValue)
        {
            // An unknown or unapproved place matches nothing rather than everything.
            if (locationFallback?.LocationPath is { } locationPath)
                query = query.Where(p => p.Location != null && p.Location.Path.StartsWith(locationPath));
            else
                query = query.Where(p => false);
        }

        if (filter.PropertyTypeId.HasValue)
            query = query.Where(p => p.PropertyTypeId == filter.PropertyTypeId.Value);

        // STG-003: a "for sale or rent" listing is both, so it must surface under either filter
        // (the UI only offers For rent / For sale; combined ads were reachable under "All" only).
        // Filtering by ForRentAndSale itself stays an exact match.
        if (filter.ListingType.HasValue)
        {
            var requested = filter.ListingType.Value;
            query = requested == ListingType.ForRentAndSale
                ? query.Where(p => p.ListingType == ListingType.ForRentAndSale)
                : query.Where(p => p.ListingType == requested || p.ListingType == ListingType.ForRentAndSale);
        }

        if (filter.Status.HasValue)
            query = query.Where(p => p.Status == filter.Status.Value);

        if (filter.Condition.HasValue)
            query = query.Where(p => p.Condition == filter.Condition.Value);

        query = ApplyPriceRange(query, filter, rates);

        if (filter.MinRooms.HasValue)
            query = query.Where(p => p.Rooms >= filter.MinRooms);

        if (filter.MaxRooms.HasValue)
            query = query.Where(p => p.Rooms <= filter.MaxRooms);

        if (filter.MinArea.HasValue)
            query = query.Where(p => p.Area >= filter.MinArea);

        if (filter.MaxArea.HasValue)
            query = query.Where(p => p.Area <= filter.MaxArea);

        // Floor range. Floor is nullable (unknown): a comparison with NULL is never true in SQL, so a listing with
        // no floor on record is left out of every floor filter and is never read as the ground floor (0).
        if (filter.FloorFrom.HasValue)
            query = query.Where(p => p.Floor >= filter.FloorFrom);

        if (filter.FloorTo.HasValue)
            query = query.Where(p => p.Floor <= filter.FloorTo);

        if (filter.HasBalcony.HasValue)
            query = query.Where(p => p.HasBalcony == filter.HasBalcony);

        if (filter.HasElevator.HasValue)
            query = query.Where(p => p.HasElevator == filter.HasElevator);

        if (filter.HasParkingSpace.HasValue)
            query = query.Where(p => p.HasParkingSpace == filter.HasParkingSpace);

        if (filter.OwnerId.HasValue)
            query = query.Where(p => p.OwnerId == filter.OwnerId);

        if (filter.AgencyId.HasValue)
            query = query.Where(p => p.AgencyId == filter.AgencyId);

        if (filter.AmenityIds is { Count: > 0 })
            query = query.Where(p =>
                filter.AmenityIds.All(aid =>
                    p.PropertyAmenities.Any(pa => pa.AmenityId == aid)));

        // Public visibility (QA Phase 7, P7-D08). Search shows listings that are on the market
        // (Available and Reserved, inside their publication window); Archived, Expired, Sold and
        // Rented never appear here. The one exception is an agency page asking for its closed
        // deals by status, which is how the Sold and Rented tabs are served.
        var now = DateTime.UtcNow;

        query = filter.AgencyId.HasValue && filter.Status is PropertyStatus.Sold or PropertyStatus.Rented
            ? query.Where(Property.ClosedDealOf(filter.Status!.Value))
            : query.Where(Property.OnMarket(now));

        // "Highest / lowest available floor": the extreme floor among the listings that satisfy every other filter
        // and are on the market, taken inside the same statement (one scalar subquery, no extra round trip), so it
        // follows the other filters. Listings without a floor are never a candidate.
        if (filter.FloorMode is { } mode)
        {
            var withFloor = query.Where(p => p.Floor != null);
            query = mode == FloorMode.Highest
                ? withFloor.Where(p => p.Floor == withFloor.Max(x => x.Floor))
                : withFloor.Where(p => p.Floor == withFloor.Min(x => x.Floor));
        }

        return query;
    }

    /// <summary>The highest or lowest floor among the listings the filters (floor filter aside) leave; null when none has a floor.</summary>
    private static async Task<int?> ResolveFloorExtremeAsync(
        AppDbContext db, PropertyFilterDto filter, FloorMode mode,
        LocationTextFallback? locationFallback, CurrencyRates rates, CancellationToken ct)
    {
        var scope = CloneWithFloorRange(filter, null);
        var withFloor = ApplyFilter(db.Properties.AsNoTracking(), scope, locationFallback, rates).Where(p => p.Floor != null);
        return mode == FloorMode.Highest
            ? await withFloor.MaxAsync(p => p.Floor, ct)
            : await withFloor.MinAsync(p => p.Floor, ct);
    }

    /// <summary>The same filters with the floor filter replaced by one floor (or removed when floor is null).</summary>
    private static PropertyFilterDto CloneWithFloorRange(PropertyFilterDto f, int? floor) => new()
    {
        Page = f.Page,
        PageSize = f.PageSize,
        SearchTerm = f.SearchTerm,
        PlaceText = f.PlaceText,
        CountryCode = f.CountryCode,
        City = f.City,
        Region = f.Region,
        GovernorateId = f.GovernorateId,
        DistrictId = f.DistrictId,
        NeighborhoodId = f.NeighborhoodId,
        LocationId = f.LocationId,
        PropertyTypeId = f.PropertyTypeId,
        ListingType = f.ListingType,
        Status = f.Status,
        Condition = f.Condition,
        MinPrice = f.MinPrice,
        MaxPrice = f.MaxPrice,
        CurrencyCode = f.CurrencyCode,
        MinRooms = f.MinRooms,
        MaxRooms = f.MaxRooms,
        MinArea = f.MinArea,
        MaxArea = f.MaxArea,
        FloorFrom = floor,
        FloorTo = floor,
        FloorMode = null,
        HasBalcony = f.HasBalcony,
        HasElevator = f.HasElevator,
        HasParkingSpace = f.HasParkingSpace,
        AmenityIds = f.AmenityIds,
        OwnerId = f.OwnerId,
        AgencyId = f.AgencyId,
        InterestGovernorateIds = f.InterestGovernorateIds,
        SortBy = f.SortBy,
        SortDescending = f.SortDescending
    };

    /// <summary>
    /// The floors that exist among the listings matching every filter EXCEPT the floor filter itself (so the choices
    /// follow the property type, price, place, ...). One grouped statement: no per-floor queries, nothing loaded
    /// into memory beyond one row per distinct floor (at most 201).
    /// </summary>
    public async Task<AvailableFloorsDto> GetAvailableFloorsAsync(
        PropertyFilterDto filter, CancellationToken ct = default)
    {
        // The floor filter is what is being chosen, so it must not narrow its own options.
        var scope = CloneWithFloorRange(filter, null);

        var rates = NeedsCurrencyRates(scope)
            ? await LoadCurrencyRatesAsync(_db, ct)
            : CurrencyRates.Empty;
        var locationFallback = await ResolveLocationFallbackAsync(_db, scope, ct);

        var rows = await ApplyFilter(_db.Properties.AsNoTracking(), scope, locationFallback, rates)
            .Where(p => p.Floor != null)
            .GroupBy(p => p.Floor!.Value)
            .Select(g => new { Floor = g.Key, Count = g.Count() })
            .OrderBy(r => r.Floor)
            .ToListAsync(ct);

        return new AvailableFloorsDto(
            rows.Count == 0 ? null : rows[0].Floor,
            rows.Count == 0 ? null : rows[^1].Floor,
            rows.Select(r => new AvailableFloorDto(r.Floor, r.Count)).ToList());
    }

    /// <summary>
    /// Whether this request has to be answered with exchange rates: a price range written in a
    /// chosen currency, or ordering by price (which compares listings of different currencies).
    /// </summary>
    public static bool NeedsCurrencyRates(PropertyFilterDto filter)
        => (!string.IsNullOrWhiteSpace(filter.CurrencyCode) && (filter.MinPrice.HasValue || filter.MaxPrice.HasValue)) ||
           string.Equals(filter.SortBy, PriceSortKey, StringComparison.OrdinalIgnoreCase);

    public static async Task<CurrencyRates> LoadCurrencyRatesAsync(AppDbContext db, CancellationToken ct = default)
    {
        var rates = await db.Currencies
            .AsNoTracking()
            .Where(currency => currency.IsActive && currency.ExchangeRateToUSD > 0)
            .Select(currency => new { currency.Code, currency.ExchangeRateToUSD })
            .ToListAsync(ct);

        // Only the search currencies are converted; other currencies match only themselves.
        return new CurrencyRates(rates
            .Where(row => SearchCurrencies.IsSupported(row.Code))
            .ToDictionary(row => row.Code, row => row.ExchangeRateToUSD));
    }

    /// <summary>
    /// MinPrice/MaxPrice. With a CurrencyCode the range is written in that currency and matches
    /// every listing whose price, converted into it, lies inside — a 100,000 USD ceiling keeps
    /// the dollar flat and the euro flat worth less than that, and drops the lira flat priced at
    /// 5,000,000,000 (QA Phase 7, P7-D01). Without a CurrencyCode the numbers are compared as
    /// written, as before, for clients that predate the currency selector.
    /// </summary>
    private static IQueryable<Property> ApplyPriceRange(
        IQueryable<Property> query, PropertyFilterDto filter, CurrencyRates? rates)
    {
        if (!filter.MinPrice.HasValue && !filter.MaxPrice.HasValue)
            return query;

        if (!string.IsNullOrWhiteSpace(filter.CurrencyCode))
        {
            var range = ListingPriceExpressions.PriceRange(
                filter.ListingType, filter.MinPrice, filter.MaxPrice,
                filter.CurrencyCode.Trim().ToUpperInvariant(), rates ?? CurrencyRates.Empty);
            return range is null ? query : query.Where(range);
        }

        if (filter.MinPrice.HasValue)
        {
            query = filter.ListingType switch
            {
                ListingType.ForRent =>
                    query.Where(p => p.ColdRent >= filter.MinPrice || p.WarmRent >= filter.MinPrice),
                ListingType.ForSale =>
                    query.Where(p => p.PurchasePrice >= filter.MinPrice),
                _ => // ForRentAndSale أو غير محدد
                    query.Where(p =>
                        (p.ColdRent >= filter.MinPrice || p.WarmRent >= filter.MinPrice) ||
                        p.PurchasePrice >= filter.MinPrice)
            };
        }

        if (filter.MaxPrice.HasValue)
        {
            query = filter.ListingType switch
            {
                ListingType.ForRent =>
                    query.Where(p =>
                        (p.ColdRent == null || p.ColdRent <= filter.MaxPrice) &&
                        (p.WarmRent == null || p.WarmRent <= filter.MaxPrice)),
                ListingType.ForSale =>
                    query.Where(p => p.PurchasePrice == null || p.PurchasePrice <= filter.MaxPrice),
                _ =>
                    query.Where(p =>
                        (p.PurchasePrice == null || p.PurchasePrice <= filter.MaxPrice) &&
                        (p.ColdRent == null || p.ColdRent <= filter.MaxPrice) &&
                        (p.WarmRent == null || p.WarmRent <= filter.MaxPrice))
            };
        }

        return query;
    }

    /// <summary>SortBy value that orders by the listing's price across currencies.</summary>
    public const string PriceSortKey = "Price";

    /// <summary>
    /// Applies the result ordering, including paid featured placement.
    ///
    /// Featured listings are promoted in the DEFAULT ordering ONLY. When the caller asked for
    /// an explicit ordering — cheapest first, largest area — that ordering is honoured exactly
    /// as asked: a paid placement must never make "cheapest first" untrue.
    ///
    /// nowUtc is a parameter rather than DateTime.UtcNow read inline, so the ordering is
    /// deterministic under test and identical across the count and page queries of one request.
    ///
    /// No index backs the featured key. It is a time-dependent expression, and a PostgreSQL
    /// expression index requires an IMMUTABLE function — now() is not one. Deliberate, not an
    /// oversight: the featured rows are a small minority and the filtered index on
    /// FeaturedUntil already serves the sweep.
    ///
    /// Public/static and side-effect free, mirroring ApplyFilter — that is what lets
    /// PropertySortOrderTests exercise the real rule with no database.
    /// </summary>
    public static IOrderedQueryable<Property> ApplySort(
        IQueryable<Property> query,
        PropertyFilterDto filter,
        DateTime nowUtc,
        CurrencyRates? rates = null)
    {
        // Property.CurrentlyFeatured is the SQL-translatable twin of the domain's
        // IsCurrentlyFeatured — a listing whose paid window has already elapsed is not
        // promoted, even in the hours before the sweep clears its flag.
        var featuredFirst = Property.CurrentlyFeatured(nowUtc);

        // Cheapest/most expensive first across currencies (QA Phase 7, P7-D01/D02): the key is the
        // price converted to dollars for the listing type being browsed, and listings without a
        // price go last whichever way the list is ordered instead of first in descending order.
        if (string.Equals(filter.SortBy, PriceSortKey, StringComparison.OrdinalIgnoreCase) &&
            filter.ListingType is ListingType.ForSale or ListingType.ForRent)
        {
            var priceInUsd = ListingPriceExpressions.EffectivePriceInUsd(filter.ListingType!.Value, rates ?? CurrencyRates.Empty);
            var missing = Expression.Lambda<Func<Property, bool>>(
                Expression.Equal(priceInUsd.Body, Expression.Constant(null, typeof(decimal?))),
                priceInUsd.Parameters);

            var byMissing = query.OrderBy(missing);
            return filter.SortDescending ? byMissing.ThenByDescending(priceInUsd) : byMissing.ThenBy(priceInUsd);
        }

        return (filter.SortBy?.ToLowerInvariant(), filter.SortDescending) switch
        {
            ("purchaseprice", true) => query.OrderByDescending(p => p.PurchasePrice),
            ("purchaseprice", false) => query.OrderBy(p => p.PurchasePrice),
            ("coldrent", true) => query.OrderByDescending(p => p.ColdRent),
            ("coldrent", false) => query.OrderBy(p => p.ColdRent),
            ("area", true) => query.OrderByDescending(p => p.Area),
            ("area", false) => query.OrderBy(p => p.Area),

            // Newest-first is the default the vast majority of traffic sees, and the only
            // place a paid placement outranks the requested order.
            ("createdat", false) => query
                .OrderByDescending(featuredFirst)
                .ThenBy(p => p.CreatedAt),
            _ => query
                .OrderByDescending(featuredFirst)
                .ThenByDescending(p => p.CreatedAt)
        };
    }
}
