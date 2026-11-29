using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Listings.Currencies;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Domain.ShortStay;
using HudhudNestApi.Infrastructure.Repositories;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Application.ShortStay.DTOs;
using HudhudNestApi.Application.ShortStay.Interfaces;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Domain.ShortStay.Enums;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Application.Common.Paging;

namespace HudhudNestApi.Infrastructure.ShortStay;

public sealed class ShortStayListingRepository : IShortStayListingRepository
{
    private readonly AppDbContext _db;
    public ShortStayListingRepository(AppDbContext db) => _db = db;

    public async Task AddAsync(ShortStayListing listing, CancellationToken ct = default)
        => await _db.ShortStayListings.AddAsync(listing, ct);

    // Split query (launch audit A6-001): one joined statement over room types x units x pricing
    // rules x minimum-stay rules x photos x amenities returned ~3,840 rows for a 20-card page
    // (EF warning 20504) and was the first thing to fall over under load. One statement per
    // collection keeps each result linear in the rows actually returned.
    private IQueryable<ShortStayListing> WithDetails() => _db.ShortStayListings
        .AsSplitQuery()
        .Include(l => l.AccommodationType)
        .Include(l => l.RoomTypes).ThenInclude(rt => rt.Units)
        .Include(l => l.RoomTypes).ThenInclude(rt => rt.PricingRules)
        .Include(l => l.RoomTypes).ThenInclude(rt => rt.MinimumStayRules)
        .Include(l => l.Photos)
        .Include(l => l.ListingAmenities).ThenInclude(a => a.Amenity);

    public async Task<ShortStayListing?> GetByIdWithDetailsAsync(Guid id, CancellationToken ct = default)
        => await WithDetails().FirstOrDefaultAsync(l => l.Id == id, ct);

    public async Task<ShortStayListing?> GetPublishedByIdWithDetailsAsync(Guid id, CancellationToken ct = default)
        => await WithDetails().FirstOrDefaultAsync(l => l.Id == id && l.IsPublished, ct);

    public async Task<IReadOnlyList<ShortStayListing>> GetByOwnerAsync(Guid ownerId, CancellationToken ct = default)
        => await WithDetails().Where(l => l.OwnerId == ownerId).OrderByDescending(l => l.CreatedAt).ThenBy(l => l.Id).ToListAsync(ct);

    public async Task<PagedResult<ShortStayListing>> SearchForAdminAsync(
        string? search, bool? takenDown, int page, int pageSize, CancellationToken ct = default)
    {
        var query = _db.ShortStayListings.AsNoTracking().Include(l => l.AccommodationType).AsQueryable();

        if (takenDown is true) query = query.Where(l => l.TakenDownAt != null);
        else if (takenDown is false) query = query.Where(l => l.TakenDownAt == null);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = $"%{EscapeLike(search.Trim())}%";
            query = query.Where(l => EF.Functions.ILike(l.Title, term, LikeEscape)
                                     || (l.City != null && EF.Functions.ILike(l.City, term, LikeEscape)));
        }

        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(l => l.CreatedAt)
            .SkipPage(page, pageSize).Take(pageSize).ToListAsync(ct);

        return new PagedResult<ShortStayListing> { Items = items, TotalCount = total, Page = page, PageSize = pageSize };
    }

    public async Task<bool> ExistsAsync(Guid id, CancellationToken ct = default)
        => await _db.ShortStayListings.AnyAsync(l => l.Id == id, ct);

    public async Task<int> CountActiveByOwnerAsync(Guid ownerId, CancellationToken ct = default)
        => await _db.ShortStayListings
            .AsNoTracking()
            .CountAsync(l => l.OwnerId == ownerId, ct);

    public async Task<int> CountActiveByOwnerIdsAsync(
        IReadOnlyCollection<Guid> ownerIds, CancellationToken ct = default)
    {
        if (ownerIds.Count == 0)
            return 0;

        return await _db.ShortStayListings
            .AsNoTracking()
            .CountAsync(l => ownerIds.Contains(l.OwnerId), ct);
    }

    public void AddPhoto(ShortStayListingPhoto photo) => _db.Set<ShortStayListingPhoto>().Add(photo);

    public void Update(ShortStayListing listing) => _db.ShortStayListings.Update(listing);

    public void Remove(ShortStayListing listing) => _db.ShortStayListings.Remove(listing);

    /// <summary>
    /// Mirrors PropertyRepository.ApplyFilter's approach: a chain of conditional .Where clauses
    /// translated entirely to SQL, never loaded into memory first. The room rules (an active room with space for the
    /// guests, a free unit, the minimum stay, the instant-booking limits) are the ones the booking enforces, see
    /// <see cref="ShortStaySearchQueries"/>.
    /// </summary>
    public async Task<PagedResult<ShortStayListing>> SearchAsync(
        ShortStayListingSearchFilter filter, CancellationToken ct = default)
    {
        var query = WithDetails().Where(l => l.IsPublished);

        // One word of the typed text is enough (S01); a word may also name a catalog place the listing is in, in any
        // language (the extra read only happens when there are words).
        var words = SearchTextNormalizer.QueryWords(filter.SearchTerm);
        var wordPlaces = ShortStaySearchQueries.PlaceFilter.None;
        if (words.Count > 0)
            wordPlaces = await ShortStaySearchQueries.ToPlaceFilterAsync(
                _db, await PropertyKeywordSearch.ResolvePlacesAsync(_db, words, ct), ct);

        if (ShortStaySearchQueries.Keyword(words, wordPlaces) is { } keyword)
            query = query.Where(keyword);

        if (!string.IsNullOrWhiteSpace(filter.City))
        {
            // % and _ typed by the caller are literal text, not wildcards (QA Phase 9): "%" used to match every listing.
            var pattern = $"%{EscapeLike(filter.City.Trim())}%";
            // City is the catalog's Arabic governorate name, so also match the governorate's
            // English name: "Damascus" finds a listing stored as "دمشق".
            query = query.Where(l =>
                (l.City != null && EF.Functions.ILike(l.City, pattern, LikeEscape))
                || (l.GovernorateId != null && _db.Governorates.Any(g =>
                    g.Id == l.GovernorateId
                    && (EF.Functions.ILike(g.NameEn, pattern, LikeEscape) || EF.Functions.ILike(g.NameAr, pattern, LikeEscape)))));
        }

        if (filter.GovernorateId.HasValue)
            query = query.Where(l => l.GovernorateId == filter.GovernorateId.Value);

        if (filter.DistrictId.HasValue)
            query = query.Where(l => l.DistrictId == filter.DistrictId.Value);

        if (filter.NeighborhoodId.HasValue)
            query = query.Where(l => l.NeighborhoodId == filter.NeighborhoodId.Value);

        if (filter.LocationId.HasValue)
            query = query.Where(ShortStaySearchQueries.InPlaces(
                await ShortStaySearchQueries.ResolveLocationAsync(_db, filter.LocationId.Value, ct)));

        if (filter.AccommodationTypeId.HasValue)
            query = query.Where(l => l.AccommodationTypeId == filter.AccommodationTypeId.Value);

        // An office page: only the listings published under that office (the stamp set at creation), never a guess
        // from who works there. Visibility (published, not taken down, not deleted) is applied by the same query as for everyone.
        if (filter.AgencyId.HasValue)
            query = query.Where(l => l.AgencyId == filter.AgencyId.Value);

        if (filter.MinBedrooms.HasValue)
            query = query.Where(l => l.Bedrooms >= filter.MinBedrooms.Value);

        if (filter.InstantBooking == true)
            query = query.Where(l => l.InstantBookingEnabled);

        if (filter.AmenityIds is { Count: > 0 })
            query = query.Where(l => filter.AmenityIds.All(id => l.ListingAmenities.Any(a => a.AmenityId == id)));

        var hasDates = filter.CheckIn.HasValue && filter.CheckOut.HasValue;
        if (hasDates || filter.Guests.HasValue)
            query = query.Where(ShortStaySearchQueries.HasBookableRoom(filter.Guests, filter.CheckIn, filter.CheckOut));

        if (hasDates && ShortStaySearchQueries.InstantLimits(
                filter.CheckIn!.Value, filter.CheckOut!.Value, ShortStayBookingPolicy.LocalToday()) is { } instant)
            query = query.Where(instant);

        CurrencyRates? rates = null;
        if (ShortStaySearchQueries.NeedsCurrencyRates(filter))
            rates = await PropertyRepository.LoadCurrencyRatesAsync(_db, ct);

        if (ShortStaySearchQueries.PriceRange(filter.MinPrice, filter.MaxPrice, filter.CurrencyCode, rates ?? CurrencyRates.Empty) is { } price)
            query = query.Where(price);

        var totalCount = await query.CountAsync(ct);

        var page = Math.Max(1, filter.Page);

        // Security audit finding (2026-09-18): SearchShortStayListingsQueryValidator now
        // rejects PageSize outside [1, 100] before this repository ever runs, but this endpoint
        // is [AllowAnonymous] -- clamping again here means a future caller that bypasses or
        // predates that validator still can't force an unbounded .Take() (matches the same
        // belt-and-suspenders pattern AdminListingService/AdminService use).
        var pageSize = Math.Clamp(filter.PageSize, 1, 100);

        // Read-only public search: no change tracking. The order is the chosen sort, then the newest, then Id, so
        // the page window is stable across the split query's statements.
        IOrderedQueryable<ShortStayListing> ordered;
        if (ShortStaySearchQueries.IsPriceSort(filter))
        {
            var lowest = ShortStaySearchQueries.LowestPriceInUsd(rates ?? CurrencyRates.Empty);
            // Listings without a comparable price go last, whichever way the price is sorted. One sort key (the price,
            // or a value beyond every price) so the price subquery runs once per listing, not once per key.
            var beyond = Expression.Constant(filter.SortDescending ? -1m : decimal.MaxValue, typeof(decimal?));
            var key = Expression.Lambda<Func<ShortStayListing, decimal?>>(
                Expression.Coalesce(lowest.Body, beyond), lowest.Parameters);
            ordered = filter.SortDescending
                ? query.AsNoTracking().OrderByDescending(key)
                : query.AsNoTracking().OrderBy(key);
        }
        else if (ShortStaySearchQueries.Relevance(words, wordPlaces) is { } relevance)
        {
            ordered = query.AsNoTracking().OrderByDescending(relevance);
        }
        else
        {
            ordered = query.AsNoTracking().OrderByDescending(l => l.PublishedAt);
        }

        var items = await ordered
            .ThenByDescending(l => l.PublishedAt)
            .ThenBy(l => l.Id)
            .SkipPage(page, pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new PagedResult<ShortStayListing>
        {
            Items = items,
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize,
        };
    }

    private const string LikeEscape = "\\";

    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
