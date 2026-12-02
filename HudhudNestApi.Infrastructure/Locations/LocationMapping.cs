using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Locations;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Locations;

/// <summary>Turns catalog rows into DTOs with their breadcrumb and the ids older code understands.</summary>
internal static class LocationMapping
{
    public static IEnumerable<int> PathIds(string path) =>
        path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse);

    public static async Task<Dictionary<int, LocationNodeDto>> LoadNodesAsync(
        AppDbContext db, IEnumerable<Location> locations, CancellationToken ct)
    {
        var ids = locations.SelectMany(l => PathIds(l.Path)).Distinct().ToList();
        if (ids.Count == 0) return new Dictionary<int, LocationNodeDto>();

        var rows = await db.Locations.AsNoTracking()
            .Where(l => ids.Contains(l.Id))
            .Select(l => new { l.Id, l.Type, l.NameAr, l.NameEn, l.NameDe, l.NameTr, l.LegacyGovernorateId, l.LegacyDistrictId, l.LegacyNeighborhoodId })
            .ToListAsync(ct);

        return rows.ToDictionary(
            r => r.Id,
            r => new LocationNodeDto(r.Id, r.Type.ToString(), r.NameAr, r.NameEn, r.NameDe,
                r.LegacyGovernorateId, r.LegacyDistrictId, r.LegacyNeighborhoodId, r.NameTr));
    }

    public static IReadOnlyList<LocationNodeDto> BuildPath(Location location, IReadOnlyDictionary<int, LocationNodeDto> nodes) =>
        PathIds(location.Path).Where(nodes.ContainsKey).Select(id => nodes[id]).ToList();

    public static LegacyLocationIds LegacyOf(IEnumerable<LocationNodeDto> path)
    {
        int? governorate = null, district = null, neighborhood = null;
        foreach (var node in path)
        {
            if (node.LegacyGovernorateId is { } g) governorate = g;
            if (node.LegacyDistrictId is { } d) district = d;
            if (node.LegacyNeighborhoodId is { } n) neighborhood = n;
        }
        return new LegacyLocationIds(governorate, district, neighborhood);
    }

    public static async Task<List<LocationDto>> ToDtosAsync(
        AppDbContext db, IReadOnlyList<Location> locations, IReadOnlyDictionary<int, string>? matchedAliases, CancellationToken ct)
    {
        var nodes = await LoadNodesAsync(db, locations, ct);
        return locations.Select(l =>
        {
            var path = BuildPath(l, nodes);
            string? alias = null;
            matchedAliases?.TryGetValue(l.Id, out alias);
            return new LocationDto(
                l.Id, l.Type.ToString(), l.ParentLocationId, l.CountryCode, l.OfficialName,
                l.NameAr, l.NameEn, l.NameDe, l.Latitude, l.Longitude, path, LegacyOf(path), alias, l.NameTr);
        }).ToList();
    }

    public static LocationType ParseType(string? value) =>
        Enum.TryParse<LocationType>(value, ignoreCase: true, out var type) && Enum.IsDefined(type)
            ? type
            : throw new HudhudNestApi.Domain.Common.Exceptions.DomainException($"Unknown location type '{value}'.");

    public static bool TryParseType(string? value, out LocationType type) =>
        Enum.TryParse(value, ignoreCase: true, out type) && Enum.IsDefined(type);
}
