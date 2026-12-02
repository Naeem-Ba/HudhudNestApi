using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Locations;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Locations;

public sealed class LocationCatalog : ILocationCatalog, ILocationResolver
{
    private const int MaxLimit = 200;
    private readonly AppDbContext _db;

    public LocationCatalog(AppDbContext db) => _db = db;

    private IQueryable<Location> Selectable() => _db.Locations.AsNoTracking()
        .Where(l => l.ApprovalStatus == LocationApprovalStatus.Approved && l.IsActive && !l.IsArchived);

    public async Task<IReadOnlyList<LocationDto>> GetCountriesAsync(CancellationToken ct = default)
    {
        var rows = await Selectable().Where(l => l.Type == LocationType.Country)
            .OrderBy(l => l.SortOrder).ThenBy(l => l.NameEn).ToListAsync(ct);
        return await LocationMapping.ToDtosAsync(_db, rows, null, ct);
    }

    public async Task<IReadOnlyList<LocationDto>> GetChildrenAsync(int? parentId, string? type, string? countryCode, CancellationToken ct = default)
    {
        var query = Selectable();

        if (parentId is null)
        {
            // No parent: the countries, or - when a country is named - its top-level places.
            if (string.IsNullOrWhiteSpace(countryCode))
                return await GetCountriesAsync(ct);

            var code = countryCode.Trim().ToUpperInvariant();
            var rootId = await Selectable().Where(l => l.Type == LocationType.Country && l.CountryCode == code)
                .Select(l => (int?)l.Id).FirstOrDefaultAsync(ct);
            if (rootId is null) return Array.Empty<LocationDto>();
            parentId = rootId;
        }

        query = query.Where(l => l.ParentLocationId == parentId);
        if (!string.IsNullOrWhiteSpace(type))
        {
            var parsed = LocationMapping.ParseType(type);
            query = query.Where(l => l.Type == parsed);
        }

        var rows = await query.OrderBy(l => l.SortOrder).ThenBy(l => l.NameEn).Take(1000).ToListAsync(ct);
        return await LocationMapping.ToDtosAsync(_db, rows, null, ct);
    }

    public async Task<IReadOnlyList<LocationDto>> GetDescendantsAsync(int ancestorId, string type, string? queryText, int limit, CancellationToken ct = default)
    {
        var ancestor = await Selectable().Where(l => l.Id == ancestorId).Select(l => new { l.Path }).FirstOrDefaultAsync(ct);
        if (ancestor is null) return Array.Empty<LocationDto>();

        var parsed = LocationMapping.ParseType(type);
        var prefix = ancestor.Path;
        var query = Selectable().Where(l => l.Type == parsed && l.Path.StartsWith(prefix) && l.Path != prefix);

        var normalized = LocationTextNormalizer.Normalize(queryText);
        if (normalized.Length > 0)
        {
            var like = "%" + LocationTextNormalizer.EscapeLike(normalized) + "%";
            query = query.Where(l => EF.Functions.Like(l.SearchText, like, "\\"));
        }

        var rows = await query.OrderBy(l => l.SortOrder).ThenBy(l => l.NameEn)
            .Take(Math.Clamp(limit, 1, 500)).ToListAsync(ct);
        return await LocationMapping.ToDtosAsync(_db, rows, null, ct);
    }

    public async Task<LocationSearchResultDto> SearchAsync(
        string queryText, int? parentId, IReadOnlyList<string>? types, string? countryCode, int limit, CancellationToken ct = default)
    {
        var normalized = LocationTextNormalizer.Normalize(queryText);
        if (normalized.Length < 1) return new LocationSearchResultDto(Array.Empty<LocationDto>(), 0);

        limit = Math.Clamp(limit, 1, MaxLimit);
        var like = "%" + LocationTextNormalizer.EscapeLike(normalized) + "%";

        var query = Selectable().Where(l => l.Type != LocationType.Country);

        if (!string.IsNullOrWhiteSpace(countryCode))
        {
            var code = countryCode.Trim().ToUpperInvariant();
            query = query.Where(l => l.CountryCode == code);
        }

        if (types is { Count: > 0 })
        {
            var parsed = types.Select(LocationMapping.ParseType).ToList();
            query = query.Where(l => parsed.Contains(l.Type));
        }

        if (parentId is { } scope)
        {
            // Results must lie inside the chosen parent: a same-named neighborhood of another city is not offered.
            var parentPath = await _db.Locations.AsNoTracking().Where(l => l.Id == scope).Select(l => l.Path).FirstOrDefaultAsync(ct);
            if (parentPath is null) return new LocationSearchResultDto(Array.Empty<LocationDto>(), 0);
            query = query.Where(l => l.Path.StartsWith(parentPath) && l.Path != parentPath);
        }

        query = query.Where(l =>
            EF.Functions.Like(l.SearchText, like, "\\") ||
            l.Aliases.Any(a => EF.Functions.Like(a.NormalizedName, like, "\\")));

        var total = await query.CountAsync(ct);
        var candidates = await query.OrderBy(l => l.SearchText.Length).ThenBy(l => l.Depth).Take(120).ToListAsync(ct);
        if (candidates.Count == 0) return new LocationSearchResultDto(Array.Empty<LocationDto>(), total);

        var ids = candidates.Select(c => c.Id).ToList();
        var aliases = (await _db.LocationAliases.AsNoTracking()
                .Where(a => ids.Contains(a.LocationId))
                .Select(a => new { a.LocationId, a.Name, a.NormalizedName })
                .ToListAsync(ct))
            .ToLookup(a => a.LocationId);

        var ranked = candidates.Select(l =>
        {
            var nameKeys = new[] { l.OfficialName, l.NameAr, l.NameEn, l.NameDe, l.NameTr }
                .Select(LocationTextNormalizer.Normalize).Where(n => n.Length > 0).ToList();
            var nameRank = BestRank(nameKeys, normalized);
            var rank = nameRank;
            string? matchedAlias = null;
            foreach (var alias in aliases[l.Id])
            {
                var aliasRank = BestRank(new[] { alias.NormalizedName }, normalized);
                // An alias is named as the reason only when it matches better than every real name.
                if (aliasRank < rank) { rank = aliasRank; matchedAlias = alias.Name; }
            }
            return (Location: l, Rank: rank, Alias: matchedAlias);
        })
        .OrderBy(x => x.Rank).ThenBy(x => x.Location.Depth).ThenBy(x => x.Location.NameEn.Length)
        .Take(limit).ToList();

        var aliasMap = ranked.Where(x => x.Alias is not null).ToDictionary(x => x.Location.Id, x => x.Alias!);
        var dtos = await LocationMapping.ToDtosAsync(_db, ranked.Select(x => x.Location).ToList(), aliasMap, ct);
        return new LocationSearchResultDto(dtos, total);
    }

    // 0 exact, 1 prefix, 2 a word starts with it, 3 contains, 99 no match.
    private static int BestRank(IEnumerable<string> keys, string query)
    {
        var best = 99;
        foreach (var key in keys)
        {
            int rank;
            if (key == query) rank = 0;
            else if (key.StartsWith(query, StringComparison.Ordinal)) rank = 1;
            else if (key.Contains(' ' + query, StringComparison.Ordinal)) rank = 2;
            else if (key.Contains(query, StringComparison.Ordinal)) rank = 3;
            else continue;

            if (rank < best) best = rank;
        }
        return best;
    }

    public async Task<LocationDto?> GetAsync(int id, CancellationToken ct = default)
    {
        var row = await Selectable().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (row is null) return null;
        return (await LocationMapping.ToDtosAsync(_db, new[] { row }, null, ct))[0];
    }

    public async Task<IReadOnlyList<LocationNodeDto>> GetHierarchyAsync(int id, CancellationToken ct = default)
    {
        var row = await Selectable().FirstOrDefaultAsync(l => l.Id == id, ct);
        if (row is null) return Array.Empty<LocationNodeDto>();
        var nodes = await LocationMapping.LoadNodesAsync(_db, new[] { row }, ct);
        return LocationMapping.BuildPath(row, nodes);
    }

    public async Task<ResolvedLocation?> ResolveAsync(int locationId, CancellationToken ct = default)
    {
        var row = await _db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == locationId, ct);
        if (row is null || !row.IsSelectable) return null;

        // Every ancestor must be usable too: a place under an archived city is not selectable.
        var ancestorIds = LocationMapping.PathIds(row.Path).Where(id => id != row.Id).ToList();
        var ancestors = await _db.Locations.AsNoTracking().Where(l => ancestorIds.Contains(l.Id)).ToListAsync(ct);
        if (ancestors.Count != ancestorIds.Count || ancestors.Any(a => !a.IsSelectable)) return null;

        var chain = ancestors.OrderBy(a => a.Depth).Append(row).ToList();
        var legacy = LocationMapping.LegacyOf(chain.Select(l => new LocationNodeDto(
            l.Id, l.Type.ToString(), l.NameAr, l.NameEn, l.NameDe, l.LegacyGovernorateId, l.LegacyDistrictId, l.LegacyNeighborhoodId, l.NameTr)));

        var city = chain.LastOrDefault(l => l.Type == LocationType.City);
        var governorate = chain.LastOrDefault(l => l.Type == LocationType.Governorate);
        var street = row.Type == LocationType.Street ? row : null;

        return new ResolvedLocation(
            row.Id, row.Type, legacy,
            city?.NameAr, city?.NameEn, governorate?.NameAr, governorate?.NameEn,
            row.CountryCode, row.Latitude, row.Longitude, street?.NameAr);
    }
}
