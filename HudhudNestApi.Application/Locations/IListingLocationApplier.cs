namespace HudhudNestApi.Application.Locations;

/// <summary>
/// What a listing stores for its place. A chosen catalog place wins and the older ids follow from it; a client that
/// only knows the older ids still gets the catalog place filled in, so both kinds of client leave consistent data.
/// </summary>
public sealed record ListingLocation(
    int? LocationId,
    LegacyLocationIds Legacy,
    bool ChosenFromCatalog,
    string? CityNameAr,
    string? GovernorateNameAr,
    string? StreetName,
    decimal? Latitude,
    decimal? Longitude);

public interface IListingLocationApplier
{
    /// <summary>
    /// Validates and resolves the place of a listing. Throws a validation failure for an unknown, inactive or
    /// unapproved place, or when the chosen place contradicts the governorate sent with it. Returns null when the
    /// request carries no place at all.
    /// </summary>
    Task<ListingLocation?> PrepareAsync(
        int? locationId, int? governorateId, int? districtId, int? neighborhoodId, CancellationToken ct = default);
}
