using FluentValidation;
using FluentValidation.Results;
using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Locations;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Locations;

public sealed class ListingLocationApplier : IListingLocationApplier
{
    private readonly ILocationResolver _resolver;
    private readonly AppDbContext _db;

    public ListingLocationApplier(ILocationResolver resolver, AppDbContext db)
    {
        _resolver = resolver;
        _db = db;
    }

    public async Task<ListingLocation?> PrepareAsync(
        int? locationId, int? governorateId, int? districtId, int? neighborhoodId, CancellationToken ct = default)
    {
        if (locationId is { } id)
        {
            var resolved = await _resolver.ResolveAsync(id, ct)
                ?? throw Fail("LocationId", "The chosen place does not exist or is not available.");

            // The governorate is the one required level; if the client sends it, it must be the chosen place's.
            if (governorateId is { } g && resolved.Legacy.GovernorateId is { } resolvedGovernorate && g != resolvedGovernorate)
                throw Fail("Location", "The chosen place does not belong to the chosen governorate.");

            return new ListingLocation(
                resolved.LocationId, resolved.Legacy, true,
                resolved.CityNameAr, resolved.GovernorateNameAr, resolved.StreetName, resolved.Latitude, resolved.Longitude);
        }

        if (governorateId is null && districtId is null && neighborhoodId is null) return null;

        // Older client: derive the catalog place from the most specific old id it sent.
        int? found = null;
        if (neighborhoodId is { } n)
            found = await _db.Locations.AsNoTracking().Where(l => l.LegacyNeighborhoodId == n).Select(l => (int?)l.Id).FirstOrDefaultAsync(ct);
        if (found is null && districtId is { } d)
            found = await _db.Locations.AsNoTracking().Where(l => l.LegacyDistrictId == d).Select(l => (int?)l.Id).FirstOrDefaultAsync(ct);
        if (found is null && governorateId is { } gov)
            found = await _db.Locations.AsNoTracking().Where(l => l.LegacyGovernorateId == gov).Select(l => (int?)l.Id).FirstOrDefaultAsync(ct);

        string? governorateName = null;
        if (governorateId is { } govId)
            governorateName = await _db.Governorates.AsNoTracking().Where(g => g.Id == govId).Select(g => g.NameAr).FirstOrDefaultAsync(ct);

        return new ListingLocation(found, new LegacyLocationIds(governorateId, districtId, neighborhoodId), false, null, governorateName, null, null, null);
    }

    private static ValidationException Fail(string property, string message) =>
        new(new[] { new ValidationFailure(property, message) });
}
