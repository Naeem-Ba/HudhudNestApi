using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Listings.Currencies;
using HudhudNestApi.Application.ShortStay.DTOs;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Domain.ShortStay;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Domain.ShortStay.Enums;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Repositories;

namespace HudhudNestApi.Infrastructure.ShortStay;

/// <summary>
/// The rules of the public short-stay search (short-stay search audit, 2026-11-14), written as expression trees so
/// PostgreSQL does all the work. They mirror what <c>CreateBookingCommandHandler</c> and
/// <c>PricingCalculationService</c> enforce, so a listing the search offers for given dates and guests is one the
/// booking will accept: an active room type with room for the guests, a free active unit, the minimum stay met, and
/// the instant-booking limits respected. Everything here is static and side-effect free.
/// </summary>
internal static class ShortStaySearchQueries
{
    /// <summary>Places the typed words (or the picked catalog place) stand for, as the ids short stays store.</summary>
    public sealed record PlaceFilter(
        IReadOnlyList<int> GovernorateIds, IReadOnlyList<int> DistrictIds, IReadOnlyList<int> NeighborhoodIds,
        IReadOnlyList<int>? LocationIds = null)
    {
        public static readonly PlaceFilter None = new([], [], []);

        /// <summary>The catalog places (the chosen one and everything inside it) a listing's LocationId may be.</summary>
        public IReadOnlyList<int> InsideLocationIds { get; } = LocationIds ?? [];

        public bool IsEmpty => GovernorateIds.Count == 0 && DistrictIds.Count == 0 && NeighborhoodIds.Count == 0
            && InsideLocationIds.Count == 0;
    }

    /// <summary>Most places one search may expand (a governorate has a few thousand neighborhoods and streets at most).</summary>
    private const int MaxSubtreeIds = 20_000;

    /// <summary>
    /// The filter for these places, including every catalog place inside them, so a listing saved against a city or a
    /// street (it has a LocationId and no older id at that level) is found by the place that contains it, exactly
    /// like a sale or rent listing. Listings that only have the older ids keep matching through those.
    /// </summary>
    public static async Task<PlaceFilter> ToPlaceFilterAsync(
        AppDbContext db, IReadOnlyList<PropertyKeywordSearch.MatchedPlace> places, CancellationToken ct)
    {
        var plain = ToPlaceFilter(places);
        if (places.Count == 0)
            return plain;

        var ids = new HashSet<int>();
        foreach (var place in places)
        {
            var path = place.Path;
            var inside = await db.Locations.AsNoTracking()
                .Where(l => l.Path.StartsWith(path))
                .Select(l => l.Id)
                .Take(MaxSubtreeIds)
                .ToListAsync(ct);
            foreach (var id in inside) ids.Add(id);
        }

        return new PlaceFilter(plain.GovernorateIds, plain.DistrictIds, plain.NeighborhoodIds, ids.ToList());
    }

    public static PlaceFilter ToPlaceFilter(IEnumerable<PropertyKeywordSearch.MatchedPlace> places)
    {
        var governorates = new List<int>();
        var districts = new List<int>();
        var neighborhoods = new List<int>();

        foreach (var place in places)
        {
            // A place is matched at its own level through the older ids (listings that only have those); the catalog
            // places inside it (cities and streets too) are matched through LocationId by ToPlaceFilterAsync.
            switch (place.Type)
            {
                case LocationType.Governorate when place.LegacyGovernorateId is { } g: governorates.Add(g); break;
                case LocationType.District when place.LegacyDistrictId is { } d: districts.Add(d); break;
                case LocationType.Neighborhood when place.LegacyNeighborhoodId is { } n: neighborhoods.Add(n); break;
            }
        }

        return new PlaceFilter(governorates, districts, neighborhoods);
    }

    /// <summary>"The listing is in one of these places."</summary>
    public static Expression<Func<ShortStayListing, bool>> InPlaces(PlaceFilter places)
    {
        var governorates = places.GovernorateIds.ToArray();
        var districts = places.DistrictIds.ToArray();
        var neighborhoods = places.NeighborhoodIds.ToArray();
        var locations = places.InsideLocationIds.ToArray();

        return l =>
            (l.GovernorateId != null && governorates.Contains(l.GovernorateId.Value))
            || (l.DistrictId != null && districts.Contains(l.DistrictId.Value))
            || (l.NeighborhoodId != null && neighborhoods.Contains(l.NeighborhoodId.Value))
            || (l.LocationId != null && locations.Contains(l.LocationId.Value));
    }

    /// <summary>
    /// The keyword search: ONE of the words in the title, description or city (spelling variants folded on both
    /// sides), or one of the places the words name. Null when there is nothing to search for.
    /// </summary>
    public static Expression<Func<ShortStayListing, bool>>? Keyword(IReadOnlyList<string> words, PlaceFilter wordPlaces)
    {
        var parts = new List<Expression<Func<ShortStayListing, bool>>>();
        foreach (var word in words)
            parts.Add(TextContains(PropertyKeywordSearch.Pattern(word)));

        if (!wordPlaces.IsEmpty)
            parts.Add(InPlaces(wordPlaces));

        return parts.Count == 0 ? null : parts.Aggregate(PropertyKeywordSearch.OrElse);
    }

    /// <summary>How many of the typed words the listing satisfies; used to rank results when there are two or more.</summary>
    public static Expression<Func<ShortStayListing, int>>? Relevance(IReadOnlyList<string> words, PlaceFilter wordPlaces)
    {
        if (words.Count < 2)
            return null;

        var patterns = words.Select(PropertyKeywordSearch.Pattern).ToArray();
        Expression<Func<ShortStayListing, int>> textHits =
            l => patterns.Count(pattern => EF.Functions.ILike(l.SearchText, pattern, "\\"));

        if (wordPlaces.IsEmpty)
            return textHits;

        var inPlace = InPlaces(wordPlaces);
        var parameter = textHits.Parameters[0];
        var placeBody = new Replacer(inPlace.Parameters[0], parameter).Visit(inPlace.Body)!;

        return Expression.Lambda<Func<ShortStayListing, int>>(
            Expression.Add(textHits.Body, Expression.Condition(placeBody, Expression.Constant(1), Expression.Constant(0))),
            parameter);
    }

    /// <summary>
    /// A room that can be booked: active, with room for <paramref name="guests"/> (the booking compares with
    /// <c>RoomType.Capacity ?? Listing.Capacity</c>), and, when dates are given, with a free active unit and the
    /// minimum stay met. Dates and guests are evaluated on the SAME room, as a booking is.
    /// </summary>
    public static Expression<Func<ShortStayListing, bool>> HasBookableRoom(int? guests, DateOnly? checkIn, DateOnly? checkOut)
    {
        var hasGuests = guests.HasValue;
        var guestCount = guests ?? 0;
        var hasDates = checkIn.HasValue && checkOut.HasValue;
        var from = checkIn ?? default;
        var to = checkOut ?? default;
        var nights = hasDates ? to.DayNumber - from.DayNumber : 0;

        return l => l.RoomTypes.Any(rt =>
            rt.IsActive
            && (!hasGuests || (rt.Capacity ?? l.Capacity) >= guestCount)
            && (!hasDates || rt.Units.Any(u =>
                u.IsActive && !u.BookingRanges.Any(r =>
                    (r.Status == UnitRangeStatus.Reserved || r.Status == UnitRangeStatus.CheckedIn
                        || r.Status == UnitRangeStatus.Blocked)
                    && r.CheckIn < to && from < r.CheckOut)))
            // PricingCalculationService.ResolveMinimumStay: the undated rule always applies, a dated rule applies when
            // the check-in date lies inside its range; the longest requirement wins.
            && (!hasDates || !rt.MinimumStayRules.Any(rule =>
                rule.MinimumNights > nights
                && ((rule.DateRangeStart == null && rule.DateRangeEnd == null)
                    || (rule.DateRangeStart != null && rule.DateRangeEnd != null
                        && from >= rule.DateRangeStart && from <= rule.DateRangeEnd)))));
    }

    /// <summary>
    /// An instant booking starts within <see cref="ShortStayBookingPolicy.InstantMaxAdvanceDays"/> days and covers at
    /// most <see cref="ShortStayBookingPolicy.InstantMaxNights"/> nights; a listing that books instantly cannot take a
    /// stay outside that. Listings that work by request have no such limit.
    /// </summary>
    public static Expression<Func<ShortStayListing, bool>>? InstantLimits(DateOnly checkIn, DateOnly checkOut, DateOnly today)
    {
        var withinLimits = checkIn <= today.AddDays(ShortStayBookingPolicy.InstantMaxAdvanceDays)
            && checkOut.DayNumber - checkIn.DayNumber <= ShortStayBookingPolicy.InstantMaxNights;
        return withinLimits ? null : (l => !l.InstantBookingEnabled);
    }

    /// <summary>
    /// MinPrice/MaxPrice on the nightly price of one active room. With a currency the range is written in it and
    /// every listing whose price, converted into it, lies inside matches; without one the numbers are compared as
    /// written (older clients). The two bounds are tested on the same room, so a listing with rooms at 10 and 500 does
    /// not match 400 to 450.
    /// </summary>
    public static Expression<Func<ShortStayListing, bool>>? PriceRange(
        decimal? min, decimal? max, string? selectedCode, CurrencyRates rates)
    {
        if (min is null && max is null)
            return null;

        if (string.IsNullOrWhiteSpace(selectedCode))
            return RoomPriceInside(null, min, max);

        var code = selectedCode.Trim().ToUpperInvariant();
        var branches = new List<(string Code, decimal? Lo, decimal? Hi)> { (code, min, max) };

        // The selected currency compares as written (also when it has no rate on file); every other currency with a
        // rate is converted; a currency without a rate never matches (no guessing).
        if (rates.TryGetRate(code, out var selectedRate))
        {
            foreach (var (other, rate) in rates.UnitsPerUsd)
            {
                if (string.Equals(other, code, StringComparison.OrdinalIgnoreCase))
                    continue;
                branches.Add((other, min is null ? null : min * rate / selectedRate, max is null ? null : max * rate / selectedRate));
            }
        }

        return branches
            .Select(branch => RoomPriceInside(branch.Code, branch.Lo, branch.Hi))
            .Aggregate(PropertyKeywordSearch.OrElse);
    }

    private static Expression<Func<ShortStayListing, bool>> RoomPriceInside(string? currency, decimal? lo, decimal? hi)
        => l => (currency == null || l.CurrencyCode == currency)
                && l.RoomTypes.Any(rt => rt.IsActive
                    && (lo == null || rt.BasePricePerNight >= lo)
                    && (hi == null || rt.BasePricePerNight <= hi));

    /// <summary>
    /// The lowest nightly price of an active room, in US dollars, so listings in different currencies sort together.
    /// A currency without a rate sorts with the listings that have no price (last). With no rates on file at all the
    /// numbers are used as written, like the property search.
    /// </summary>
    public static Expression<Func<ShortStayListing, decimal?>> LowestPriceInUsd(CurrencyRates rates)
    {
        Expression<Func<ShortStayListing, decimal?>> lowest =
            l => l.RoomTypes.Where(rt => rt.IsActive).Min(rt => (decimal?)rt.BasePricePerNight);

        if (rates.UnitsPerUsd.Count == 0)
            return lowest;

        // The room price appears ONCE in the SQL (a correlated subquery per row); only the divisor depends on the currency.
        // Repeating the subquery in every currency branch made each listing run it several times per sort (about 3 s for
        // 10,000 listings); a currency without a rate gets a null divisor, so its price is null and sorts last.
        var parameter = lowest.Parameters[0];
        Expression divisor = Expression.Constant(null, typeof(decimal?));
        foreach (var (code, rate) in rates.UnitsPerUsd)
        {
            var isCurrency = Expression.Equal(
                Expression.Property(parameter, nameof(ShortStayListing.CurrencyCode)),
                Expression.Constant(code));
            divisor = Expression.Condition(isCurrency, Expression.Constant((decimal?)rate, typeof(decimal?)), divisor);
        }
        var result = Expression.Divide(lowest.Body, divisor);

        return Expression.Lambda<Func<ShortStayListing, decimal?>>(result, parameter);
    }

    public static bool NeedsCurrencyRates(ShortStayListingSearchFilter filter)
        => (!string.IsNullOrWhiteSpace(filter.CurrencyCode) && (filter.MinPrice.HasValue || filter.MaxPrice.HasValue))
           || IsPriceSort(filter);

    public static bool IsPriceSort(ShortStayListingSearchFilter filter)
        => string.Equals(filter.SortBy, ShortStayListingSearchFilter.PriceSortKey, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The place the catalog entry stands for, as the ids short stays store. An unknown, unapproved or level-less
    /// place yields an empty filter, which matches nothing (never everything).
    /// </summary>
    public static async Task<PlaceFilter> ResolveLocationAsync(AppDbContext db, int locationId, CancellationToken ct)
    {
        var place = await db.Locations.AsNoTracking()
            .Where(l => l.Id == locationId && l.ApprovalStatus == LocationApprovalStatus.Approved)
            .Select(l => new PropertyKeywordSearch.MatchedPlace(
                l.Path, l.Type, l.LegacyGovernorateId, l.LegacyDistrictId, l.LegacyNeighborhoodId))
            .FirstOrDefaultAsync(ct);

        return place is null ? PlaceFilter.None : await ToPlaceFilterAsync(db, [place], ct);
    }

    private static Expression<Func<ShortStayListing, bool>> TextContains(string pattern)
        => l => EF.Functions.ILike(l.SearchText, pattern, "\\");

    private sealed class Replacer(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}
