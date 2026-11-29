namespace HudhudNestApi.Application.ShortStay.DTOs;

/// <summary>
/// Search filter for published, bookable listings. When CheckIn/CheckOut are both set, results
/// are additionally restricted to listings that have at least one Unit free for that exact
/// range — filtering happens entirely in the database (see
/// IShortStayListingRepository.SearchAsync), never by loading everything into memory.
/// </summary>
public sealed class ShortStayListingSearchFilter
{
    /// <summary>The city/governorate as text. Kept for older clients; the place picker sends the ids below instead.</summary>
    public string? City { get; init; }

    /// <summary>
    /// Free text: ONE matching word in the title, description or city, or the name of a catalog place the listing is
    /// in (in any language), is enough (short-stay search audit S01).
    /// </summary>
    public string? SearchTerm { get; init; }

    public int? AccommodationTypeId { get; init; }

    // Where: the legacy governorate/district/neighborhood ids the listing stores, or a catalog place (any level)
    // that is translated into them (S06).
    public int? GovernorateId { get; init; }
    public int? DistrictId { get; init; }
    public int? NeighborhoodId { get; init; }
    public int? LocationId { get; init; }

    public DateOnly? CheckIn { get; init; }
    public DateOnly? CheckOut { get; init; }

    /// <summary>People who sleep there (adults and children). Compared with the capacity of the room that is booked.</summary>
    public int? Guests { get; init; }

    /// <summary>Only the listings published under this office (its public page).</summary>
    public Guid? AgencyId { get; init; }

    public int? MinBedrooms { get; init; }
    public bool? InstantBooking { get; init; }

    /// <summary>Every one of these amenities must be offered.</summary>
    public IReadOnlyList<Guid>? AmenityIds { get; init; }

    public decimal? MinPrice { get; init; }
    public decimal? MaxPrice { get; init; }

    /// <summary>The currency MinPrice/MaxPrice are written in; listings priced in other currencies are converted (S05).</summary>
    public string? CurrencyCode { get; init; }

    /// <summary>"newest" (default) or "price" (nightly price, converted to one currency so lira and dollars compare).</summary>
    public string? SortBy { get; init; }
    public bool SortDescending { get; init; }

    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;

    public const string PriceSortKey = "price";
    public const string NewestSortKey = "newest";
}
