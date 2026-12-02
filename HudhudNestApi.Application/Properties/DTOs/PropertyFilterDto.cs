using HudhudNestApi.Domain.Enums;

namespace HudhudNestApi.Application.Properties.DTOs;

/// <summary>
/// Filter/search parameters for property listings.
/// Supports global multi-country search from day 1.
/// </summary>
public sealed class PropertyFilterDto : IListingDateFilter
{
    // Pagination
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;  // Default 20, max 100

    // Free-text keyword search over the listing's text (title, description, street, landmark, city, region,
    // district and neighborhood text) and over the names of the catalog places it matches in any language.
    // ONE matching word is enough (search audit S01); the more words match, the higher the listing ranks in the
    // default order. Independent of, and AND'ed with, every other filter below (Phase 3).
    public string? SearchTerm { get; set; }

    /// <summary>
    /// A place typed as text (a street, an area that is not in the catalog): unlike <see cref="SearchTerm"/> this is a
    /// FILTER, so every word of it must be found in the listing's text (title, description, street, landmark, city,
    /// region, district and neighborhood text). Words that only say "street" or "district" are ignored.
    /// </summary>
    public string? PlaceText { get; set; }

    // Location filters
    public string? CountryCode { get; set; }   // ISO 3166-1 alpha-2
    public string? City { get; set; }
    public string? Region { get; set; }

    // Structured location filters (tech-debt cleanup — see Phase-0 notes).
    // Prefer these over the free-text City/Region filters above when available:
    // they match against the FK id instead of doing a substring/ILIKE scan.
    public int? GovernorateId { get; set; }
    public int? DistrictId { get; set; }
    public int? NeighborhoodId { get; set; }

    /// <summary>
    /// A place in the location catalog at any level (also a city or a street, which have no older id). Matches
    /// listings placed at that place or anywhere inside it. Combine with the older ids only when they agree.
    /// </summary>
    public int? LocationId { get; set; }

    public int? PropertyTypeId { get; set; }

    // Type / Status
    public ListingType? ListingType { get; set; }
    public PropertyStatus? Status { get; set; }
    public PropertyCondition? Condition { get; set; }

    // Price range
    public decimal? MinPrice { get; set; }
    public decimal? MaxPrice { get; set; }
    public string? CurrencyCode { get; set; }

    // Property details
    public int? MinRooms { get; set; }
    public int? MaxRooms { get; set; }
    public decimal? MinArea { get; set; }
    public decimal? MaxArea { get; set; }

    // Floor. 0 is the ground floor (the write rules allow 0..200, no basements). A listing with no floor on record is
    // never matched by any floor filter: unknown is not the ground floor.

    /// <summary>Lowest floor wanted. With <see cref="FloorTo"/> equal to it, one specific floor.</summary>
    public int? FloorFrom { get; set; }

    /// <summary>Highest floor wanted.</summary>
    public int? FloorTo { get; set; }

    /// <summary>
    /// The highest or the lowest floor that exists among the listings matching every other filter, resolved by the
    /// database in the same statement as the list. Cannot be combined with <see cref="FloorFrom"/>/<see cref="FloorTo"/>.
    /// </summary>
    public FloorMode? FloorMode { get; set; }

    // Features
    public bool? HasBalcony { get; set; }
    public bool? HasElevator { get; set; }
    public bool? HasParkingSpace { get; set; }

    // Amenities (list of AmenityIds)
    public List<Guid>? AmenityIds { get; set; }

    // Owner filter
    public Guid? OwnerId { get; set; }

    // Agency filter — RELEASE-BLOCKERS-AR.md B-5. Same shape as OwnerId above: a public,
    // anonymous "this agency's other listings" filter, not an authorization boundary.
    public Guid? AgencyId { get; set; }

    /// <summary>
    /// The governorates the caller is interested in, as one comma-separated list of at most
    /// <see cref="MaxInterestGovernorates"/> ids ("3,7"). The client builds it from the user's
    /// own profile area and their last searched areas; the server stores nothing about it.
    /// It only changes the order of the default (newest-first) list: featured ads whose
    /// governorate is in this set come before other featured ads. A single string so that the
    /// cache key is one stable value (see <see cref="ParseInterestGovernorateIds"/>).
    /// </summary>
    public string? InterestGovernorateIds { get; set; }

    public const int MaxInterestGovernorates = 3;

    /// <summary>
    /// The distinct, positive ids in <see cref="InterestGovernorateIds"/>, sorted ascending so
    /// that "7,3" and "3,7" are one set. Empty when the value is absent or malformed (the
    /// validator rejects malformed values before this is ever used for a query).
    /// </summary>
    public IReadOnlyList<int> ParseInterestGovernorateIds()
        => TryParseInterestGovernorateIds(InterestGovernorateIds, out var ids) ? ids : [];

    public static bool TryParseInterestGovernorateIds(string? raw, out IReadOnlyList<int> ids)
    {
        ids = [];
        if (string.IsNullOrWhiteSpace(raw))
            return true;

        var parsed = new SortedSet<int>();
        foreach (var part in raw.Split(',', StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var id) || id <= 0)
                return false;
            parsed.Add(id);
        }

        if (parsed.Count > MaxInterestGovernorates)
            return false;

        ids = parsed.ToArray();
        return true;
    }

    // Listing date filter (2026-12-02). All optional; absent = no date filter. See ListingDateWindow.
    public string? DatePreset { get; set; }
    public DateTime? DateFrom { get; set; }
    public DateTime? DateTo { get; set; }
    public string? DateBasis { get; set; }

    // Sort. CreatedAt (default) keeps the featured-first list, now ordered by the listing's date (see DateBasis);
    // Date is a flat order by that date (SortDescending=false: oldest first); Price/Area/... as before.
    public string SortBy { get; set; } = "CreatedAt";
    public bool SortDescending { get; set; } = true;
}

