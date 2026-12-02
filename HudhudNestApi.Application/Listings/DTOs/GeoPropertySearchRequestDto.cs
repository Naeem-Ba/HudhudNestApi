using HudhudNestApi.Domain.Enums;

namespace HudhudNestApi.Application.Listings.DTOs;

/// <summary>
/// Geo search filter. Default radius is 5 km and maximum allowed radius is 50 km.
/// Page and PageSize are capped so one request cannot scan/page beyond 1000 rows.
/// Price filtering matches any populated price field for MinPrice and requires all populated
/// price fields to be below MaxPrice, preserving the existing rental/purchase mixed-listing behavior.
/// </summary>
public sealed class GeoPropertySearchRequestDto : HudhudNestApi.Application.Properties.IListingDateFilter
{
    /// <summary>
    /// Required (validated). Nullable only so that a request without coordinates can be told
    /// apart from one at 0,0 and refused with a message instead of silently searching the Atlantic.
    /// </summary>
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }

    /// <summary>Search radius in kilometers. Default: 5 km.</summary>
    public decimal RadiusKm { get; set; } = 5m;

    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;

    public string? CountryCode { get; set; }
    public string? City { get; set; }
    public string? Region { get; set; }

    public ListingType? ListingType { get; set; }
    public PropertyStatus? Status { get; set; }
    public PropertyCondition? Condition { get; set; }

    public decimal? MinPrice { get; set; }
    public decimal? MaxPrice { get; set; }
    public string? CurrencyCode { get; set; }

    public int? MinRooms { get; set; }
    public int? MaxRooms { get; set; }
    public decimal? MinArea { get; set; }
    public decimal? MaxArea { get; set; }

    /// <summary>Floor range (0 = ground floor); a listing with no floor on record never matches. Same meaning as in PropertyFilterDto.</summary>
    public int? FloorFrom { get; set; }
    public int? FloorTo { get; set; }

    public bool? HasBalcony { get; set; }
    public bool? HasElevator { get; set; }
    public bool? HasParkingSpace { get; set; }

    public Guid? OwnerId { get; set; }

    /// <summary>Only listings published under this office (its profile page's "near me"), like the list's AgencyId.</summary>
    public Guid? AgencyId { get; set; }

    // The rest of the list's filters, so "near me" answers the same question the person asked on the list page
    // instead of silently dropping them (search audit F05). All optional; same meaning as in PropertyFilterDto.

    /// <summary>One matching word is enough; also matches the names of catalog places in any language.</summary>
    public string? SearchTerm { get; set; }

    /// <summary>A place typed as text: every word must be found in the listing's text.</summary>
    public string? PlaceText { get; set; }

    public int? PropertyTypeId { get; set; }
    public int? GovernorateId { get; set; }
    public int? DistrictId { get; set; }
    public int? NeighborhoodId { get; set; }

    /// <summary>A catalog place at any level; matches listings placed in it or anywhere inside it.</summary>
    public int? LocationId { get; set; }

    /// <summary>Every amenity listed must be present on the listing.</summary>
    public List<Guid>? AmenityIds { get; set; }

    // Listing date filter (2026-12-02), same meaning as on the list search. Results stay nearest-first.
    public string? DatePreset { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public string? DateBasis { get; set; }
}

