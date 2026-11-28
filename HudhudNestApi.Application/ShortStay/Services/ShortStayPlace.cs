using HudhudNestApi.Application.Locations;
using HudhudNestApi.Application.ShortStay.Interfaces;

namespace HudhudNestApi.Application.ShortStay.Services;

/// <summary>What a short-stay listing stores for its place: the catalog place and the older ids that follow from it.</summary>
public sealed record ShortStayPlaceResult(
    int? LocationId, int? GovernorateId, int? DistrictId, int? NeighborhoodId, string? City);

/// <summary>
/// Resolves the place of a short-stay listing through the platform's one location system (<see cref="IListingLocationApplier"/>,
/// the same service sale and rent listings use). A place chosen from the catalog decides the older ids; a client that
/// only knows the older ids is validated as before and gets its catalog place derived, so both leave the same data.
/// </summary>
public static class ShortStayPlace
{
    private const int MaxCityLength = 100;

    public static async Task<ShortStayPlaceResult> ResolveAsync(
        IListingLocationApplier applier,
        IShortStayLocationResolver legacyResolver,
        int? locationId,
        int? governorateId,
        int? districtId,
        int? neighborhoodId,
        string? fallbackCity,
        CancellationToken ct)
    {
        if (locationId.HasValue)
        {
            var chosen = await applier.PrepareAsync(locationId, governorateId, districtId, neighborhoodId, ct);
            if (chosen is not null)
            {
                var name = chosen.CityNameAr ?? chosen.GovernorateNameAr ?? fallbackCity;
                return new ShortStayPlaceResult(
                    chosen.LocationId,
                    chosen.Legacy.GovernorateId, chosen.Legacy.DistrictId, chosen.Legacy.NeighborhoodId,
                    Clip(name));
            }
        }

        // Older client (or no place at all): the old validation stays the authority, the catalog place follows from it.
        var city = await legacyResolver.ResolveCityAsync(governorateId, districtId, neighborhoodId, fallbackCity, ct);
        var derived = await applier.PrepareAsync(null, governorateId, districtId, neighborhoodId, ct);
        return new ShortStayPlaceResult(derived?.LocationId, governorateId, districtId, neighborhoodId, city);
    }

    private static string? Clip(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim();
        return text.Length <= MaxCityLength ? text : text[..MaxCityLength];
    }
}
