using System.Globalization;
using HudhudNestApi.Domain.Enums;

namespace HudhudNestApi.Application.Marketing.HomeCards;

/// <summary>Which kind of signal decided the visitor's interest. Exactly one source is used: searches are never blended.</summary>
public enum HomeInterestSource
{
    None = 0,
    CurrentSearch = 1,
    SavedSearch = 2,
    LastSearchArea = 3,
    DeviceLocation = 4,
    DefaultArea = 5
}

/// <summary>What the visitor wants, as the visitor's own search says it. Every part is optional: a missing one is neutral, never an exclusion.</summary>
public sealed record HomeCriteria(
    ListingType? ListingType = null,
    int? PropertyTypeId = null,
    decimal? MinPrice = null,
    decimal? MaxPrice = null,
    string? CurrencyCode = null,
    int? MinRooms = null,
    int? MaxRooms = null,
    decimal? MinArea = null,
    decimal? MaxArea = null,
    int? FloorFrom = null,
    int? FloorTo = null)
{
    public static readonly HomeCriteria None = new();

    public bool HasPrice => MinPrice.HasValue || MaxPrice.HasValue;
    public bool HasRooms => MinRooms.HasValue || MaxRooms.HasValue;
    public bool HasArea => MinArea.HasValue || MaxArea.HasValue;
    public bool HasFloor => FloorFrom.HasValue || FloorTo.HasValue;

    /// <summary>How many specifications were given.</summary>
    public int Count =>
        (ListingType.HasValue ? 1 : 0) + (PropertyTypeId.HasValue ? 1 : 0) + (HasPrice ? 1 : 0) +
        (HasRooms ? 1 : 0) + (HasArea ? 1 : 0) + (HasFloor ? 1 : 0);

    public bool IsEmpty => Count == 0;
}

/// <summary>
/// The place the visitor is interested in: an administrative area (from the catalogue ids) and/or a point. A point
/// always comes from the device with the visitor's consent and is rounded before use; it is never stored.
/// </summary>
public sealed record HomeArea(
    int? GovernorateId = null,
    int? DistrictId = null,
    int? NeighborhoodId = null,
    int? LocationId = null,
    double? Latitude = null,
    double? Longitude = null)
{
    public static readonly HomeArea None = new();

    public bool HasPlace => GovernorateId.HasValue || DistrictId.HasValue || NeighborhoodId.HasValue || LocationId.HasValue;
    public bool HasPoint => Latitude.HasValue && Longitude.HasValue;
    public bool IsKnown => HasPlace || HasPoint;
}

public sealed record HomeInterest(HomeInterestSource Source, HomeArea Area, HomeCriteria Criteria)
{
    public static readonly HomeInterest Unknown = new(HomeInterestSource.None, HomeArea.None, HomeCriteria.None);

    /// <summary>
    /// A key that is the same for two visitors with the same interest and different for any difference that changes the
    /// answer. It holds no identity: it is built only from the resolved area and specifications, so two people with the
    /// same interest share one cached answer (public listings only) and no one's search leaks to anyone.
    /// </summary>
    public string Fingerprint()
    {
        var c = Criteria;
        var a = Area;
        var inv = CultureInfo.InvariantCulture;
        return string.Join('|',
            (int)Source,
            a.GovernorateId, a.DistrictId, a.NeighborhoodId, a.LocationId,
            // ~1 km: the point is only ever used to find "near here", and a finer key would defeat the cache.
            a.Latitude?.ToString("0.00", inv), a.Longitude?.ToString("0.00", inv),
            (int?)c.ListingType, c.PropertyTypeId,
            c.MinPrice?.ToString("0.##", inv), c.MaxPrice?.ToString("0.##", inv), c.CurrencyCode?.ToUpperInvariant(),
            c.MinRooms, c.MaxRooms, c.MinArea?.ToString("0.##", inv), c.MaxArea?.ToString("0.##", inv), c.FloorFrom, c.FloorTo);
    }
}

/// <summary>What the home page sends (query string). Nothing here is trusted: every number is range-checked and every id is only ever a filter.</summary>
public sealed class HomeCardsRequest
{
    public string? Language { get; set; }

    /// <summary>mobile, tablet or desktop: only used to count statistics, never to change the selection.</summary>
    public string? Device { get; set; }

    // Current search (what the visitor typed or picked on this visit).
    public int? GovernorateId { get; set; }
    public int? DistrictId { get; set; }
    public int? NeighborhoodId { get; set; }
    public int? LocationId { get; set; }
    public int? ListingType { get; set; }
    public int? PropertyTypeId { get; set; }
    public decimal? MinPrice { get; set; }
    public decimal? MaxPrice { get; set; }
    public string? CurrencyCode { get; set; }
    public int? MinRooms { get; set; }
    public int? MaxRooms { get; set; }
    public decimal? MinArea { get; set; }
    public decimal? MaxArea { get; set; }
    public int? FloorFrom { get; set; }
    public int? FloorTo { get; set; }

    /// <summary>sale, rent or shortStay: the visitor's intent when no listing type is given (short-stay is a separate catalogue; used for campaigns only).</summary>
    public string? Intent { get; set; }

    /// <summary>The governorate of the last area the visitor searched, kept on the visitor's own device (no server copy).</summary>
    public int? LastGovernorateId { get; set; }

    /// <summary>Device position. Sent only after the visitor allowed it; never stored, never logged, rounded before use.</summary>
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }

    public bool HasCurrentSearchArea => GovernorateId.HasValue || DistrictId.HasValue || NeighborhoodId.HasValue || LocationId.HasValue;
}
