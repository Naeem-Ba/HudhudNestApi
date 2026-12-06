using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Search.Interfaces;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Search.Entities;
using Microsoft.Extensions.Options;

namespace HudhudNestApi.Application.Marketing.HomeCards;

/// <summary>
/// Decides which signal defines the visitor's interest. One source is used for the whole interest, in this order:
/// (1) the current search; (2) the most relevant saved search of the signed-in account (its area AND its specifications
/// together, never mixed with anything else); (3) the area of the last search kept on the visitor's device; (4) the device
/// position, when the visitor allowed it; (5) the account's own home governorate or the configured default area.
/// A current search that gives specifications but no place gets its place from sources 3-5 (a place, never someone's other specs).
/// </summary>
public sealed class HomeInterestResolver
{
    private readonly ISavedSearchRepository _savedSearches;
    private readonly IHomeCardCandidateReader _reader;
    private readonly HomeCardsOptions _options;

    public HomeInterestResolver(ISavedSearchRepository savedSearches, IHomeCardCandidateReader reader, IOptions<HomeCardsOptions> options)
    {
        _savedSearches = savedSearches;
        _reader = reader;
        _options = options.Value;
    }

    public async Task<HomeInterest> ResolveAsync(HomeCardsRequest request, Guid? userId, CancellationToken ct)
    {
        var criteria = CriteriaFrom(request);
        var place = PlaceFrom(request);

        // 1. The current search.
        if (place.HasPlace || !criteria.IsEmpty)
        {
            var area = place;
            if (!area.HasPlace)
                (area, _) = await FallbackAreaAsync(request, userId, ct);
            return new HomeInterest(HomeInterestSource.CurrentSearch, area, criteria);
        }

        // 2. A saved search of the caller. The id comes from the token only, never from the request.
        if (userId is { } id)
        {
            var saved = await MostRelevantSavedSearchAsync(id, ct);
            if (saved is not null)
                return saved;
        }

        // 3-5. A place only.
        var (fallback, source) = await FallbackAreaAsync(request, userId, ct);
        return fallback.IsKnown
            ? new HomeInterest(source, fallback, HomeCriteria.None)
            : HomeInterest.Unknown;
    }

    /// <summary>The saved search the account used or was told about most recently, among the searches that are not paused and say something.</summary>
    private async Task<HomeInterest?> MostRelevantSavedSearchAsync(Guid userId, CancellationToken ct)
    {
        var searches = await _savedSearches.GetByUserIdAsync(userId, ct);
        var best = searches
            .Where(s => !s.IsDeleted && !s.IsPaused)
            .Select(s => (Search: s, Interest: FromSavedSearch(s)))
            .Where(x => x.Interest.Area.HasPlace || !x.Interest.Criteria.IsEmpty)
            .OrderByDescending(x => x.Search.LastNotifiedAt ?? x.Search.UpdatedAt)
            .ThenByDescending(x => x.Search.CreatedAt)
            .FirstOrDefault();

        if (best.Search is null)
            return null;

        var interest = best.Interest;
        if (!interest.Area.HasPlace)
        {
            // A saved search with only specifications: it still has no place, so a place-only signal completes it.
            var (area, _) = await FallbackAreaAsync(new HomeCardsRequest(), userId, ct);
            interest = interest with { Area = area };
        }

        return interest;
    }

    private static HomeInterest FromSavedSearch(SavedSearch s)
    {
        var criteria = new HomeCriteria(
            s.ListingType, s.PropertyTypeId, Positive(s.MinPrice), Positive(s.MaxPrice), Currency(s.CurrencyCode),
            s.MinRooms, s.MaxRooms, Positive(s.MinArea), Positive(s.MaxArea), s.FloorFrom, s.FloorTo);
        var area = new HomeArea(s.GovernorateId, s.DistrictId, s.NeighborhoodId);
        return new HomeInterest(HomeInterestSource.SavedSearch, area, criteria);
    }

    private async Task<(HomeArea Area, HomeInterestSource Source)> FallbackAreaAsync(HomeCardsRequest request, Guid? userId, CancellationToken ct)
    {
        if (request.LastGovernorateId is > 0 and < 1000)
            return (new HomeArea(GovernorateId: request.LastGovernorateId), HomeInterestSource.LastSearchArea);

        if (PointFrom(request) is { } point)
            return (new HomeArea(Latitude: point.Latitude, Longitude: point.Longitude), HomeInterestSource.DeviceLocation);

        if (userId is { } id && await _reader.GetHomeGovernorateAsync(id, ct) is { } home)
            return (new HomeArea(GovernorateId: home), HomeInterestSource.DefaultArea);

        if (_options.DefaultGovernorateId > 0)
            return (new HomeArea(GovernorateId: _options.DefaultGovernorateId), HomeInterestSource.DefaultArea);

        return (HomeArea.None, HomeInterestSource.None);
    }

    // ── Sanitising: nothing from the request is trusted, and a bad value is dropped, never an error (the page must not break). ──

    public static HomeCriteria CriteriaFrom(HomeCardsRequest r)
    {
        var listingType = r.ListingType is { } t && Enum.IsDefined(typeof(ListingType), t) ? (ListingType?)t : null;
        listingType ??= IntentListingType(r.Intent);

        var minPrice = Positive(r.MinPrice);
        var maxPrice = Positive(r.MaxPrice);
        if (minPrice is { } lo && maxPrice is { } hi && lo > hi)
            (minPrice, maxPrice) = (hi, lo);

        return new HomeCriteria(
            listingType,
            r.PropertyTypeId is > 0 and < 10_000 ? r.PropertyTypeId : null,
            minPrice, maxPrice,
            (minPrice.HasValue || maxPrice.HasValue) ? Currency(r.CurrencyCode) : null,
            Range(r.MinRooms, 0, 50), Range(r.MaxRooms, 0, 50),
            Positive(r.MinArea), Positive(r.MaxArea),
            Range(r.FloorFrom, 0, 200), Range(r.FloorTo, 0, 200));
    }

    private static HomeArea PlaceFrom(HomeCardsRequest r) => new(
        Id(r.GovernorateId), Id(r.DistrictId), Id(r.NeighborhoodId), Id(r.LocationId));

    /// <summary>The device position, validated and rounded to about 1 km. The unrounded value never leaves this method.</summary>
    public static (double Latitude, double Longitude)? PointFrom(HomeCardsRequest r)
    {
        if (r.Latitude is not { } lat || r.Longitude is not { } lng)
            return null;
        if (double.IsNaN(lat) || double.IsNaN(lng) || lat is < -90 or > 90 || lng is < -180 or > 180)
            return null;
        return (Math.Round(lat, 2), Math.Round(lng, 2));
    }

    public static ListingType? IntentListingType(string? intent) => intent?.Trim().ToLowerInvariant() switch
    {
        "sale" => ListingType.ForSale,
        "rent" => ListingType.ForRent,
        _ => null
    };

    private static int? Id(int? value) => value is > 0 and < 1_000_000 ? value : null;
    private static int? Range(int? value, int min, int max) => value is { } v && v >= min && v <= max ? v : null;
    private static decimal? Positive(decimal? value) => value is > 0 and < 1_000_000_000_000m ? value : null;
    private static string? Currency(string? code) => code is { Length: 3 } c && c.All(char.IsAsciiLetter) ? c.ToUpperInvariant() : null;
}
