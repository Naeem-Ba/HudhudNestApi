using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Locations;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Locations;

/// <summary>
/// Catalog first, provider second. The provider is asked only on an explicit map search or a settled pin, its
/// answers are matched back to catalog places, and a failing provider never fails the call: the catalog result
/// is returned with a status saying the map part was unavailable.
/// </summary>
public sealed class LocationEngine : ILocationEngine
{
    public const string Attribution = "© OpenStreetMap contributors";
    private const int LocalLimit = 8;

    private readonly AppDbContext _db;
    private readonly ILocationCatalog _catalog;
    private readonly IGeocodingProvider _provider;
    private readonly LocationProofProtector _proofs;

    public LocationEngine(AppDbContext db, ILocationCatalog catalog, IGeocodingProvider provider, LocationProofProtector proofs)
    {
        _db = db;
        _catalog = catalog;
        _provider = provider;
        _proofs = proofs;
    }

    public async Task<MapSearchResultDto> SearchMapAsync(
        string query, int? parentId, string countryCode, string language, bool includeProvider, CancellationToken ct = default)
    {
        language = NormalizeLanguage(language);
        var local = await _catalog.SearchAsync(query, parentId, null, countryCode, LocalLimit, ct);

        var suggestions = local.Items.Select(l => new MapSuggestionDto(
            SuggestionSource.Local, l.Type, DisplayName(l, language), string.Join("، ", l.Path.Select(n => NameOf(n, language)).Reverse()),
            l.Latitude, l.Longitude, l.Id, null, null,
            l.Path.Select(n => new MapChainItemDto(n.Type, NameOf(n, language), n.Id)).ToList(), null, null)).ToList();

        if (!includeProvider)
            return new MapSearchResultDto(suggestions, ProviderStatus.Skipped, null);

        var settings = await GetSettingsAsync(ct);
        if (!settings.ExternalLookupEnabled || !_provider.IsEnabled)
            return new MapSearchResultDto(suggestions, ProviderStatus.Disabled, null);

        var result = await _provider.SearchAsync(query, countryCode, language, ct);
        if (result.Status != ProviderStatus.Ok)
            return new MapSearchResultDto(suggestions, result.Status, null);

        HashSet<int>? scope = null;
        if (parentId is { } scoped)
        {
            var scopePath = await _db.Locations.AsNoTracking().Where(l => l.Id == scoped).Select(l => l.Path).FirstOrDefaultAsync(ct);
            if (scopePath is not null) scope = LocationMapping.PathIds(scopePath).ToHashSet();
        }

        var known = suggestions.Where(s => s.LocationId is not null).Select(s => s.LocationId!.Value).ToHashSet();
        foreach (var place in result.Value)
        {
            var suggestion = await ToSuggestionAsync(place, countryCode, language, ct);

            var matched = suggestion.Chain.Where(c => c.MatchedLocationId is not null).Select(c => c.MatchedLocationId!.Value).ToList();
            // Stay inside the area the user is working in: a neighborhood of another city is not offered.
            if (scope is not null && matched.Count > 0 && parentId is { } p && !matched.Contains(p) && !matched.All(scope.Contains))
                continue;

            if (suggestion.LocationId is { } existing && known.Contains(existing)) continue;
            if (suggestion.LocationId is { } id) known.Add(id);
            suggestions.Add(suggestion);
        }

        return new MapSearchResultDto(suggestions, ProviderStatus.Ok, Attribution);
    }

    public async Task<ReverseGeocodeDto> ReverseAsync(decimal latitude, decimal longitude, string language, CancellationToken ct = default)
    {
        language = NormalizeLanguage(language);
        var settings = await GetSettingsAsync(ct);
        if (!settings.ExternalLookupEnabled || !_provider.IsEnabled)
            return new ReverseGeocodeDto(false, null, null, Array.Empty<MapChainItemDto>(), null, ProviderStatus.Disabled, null);

        var result = await _provider.ReverseAsync(latitude, longitude, language, ct);
        if (result.Status != ProviderStatus.Ok)
            return new ReverseGeocodeDto(false, null, null, Array.Empty<MapChainItemDto>(), null, result.Status, null);

        if (result.Value is null)
            return new ReverseGeocodeDto(false, null, null, Array.Empty<MapChainItemDto>(), null, ProviderStatus.Ok, Attribution);

        var place = result.Value;
        var countryCode = (await CountryOfAsync(place, ct)) ?? "SY";
        var chain = await MatchChainAsync(place.Address, countryCode, ct);

        LocationDto? matched = null;
        var deepest = chain.LastOrDefault(c => c.MatchedLocationId is not null && c.Type != nameof(LocationType.Street));
        if (deepest?.MatchedLocationId is { } matchedId)
            matched = await _catalog.GetAsync(matchedId, ct);

        // A provider that answers with the street itself (not an address that merely contains one) still counts.
        if (place.Type == nameof(LocationType.Street) && chain.All(c => c.Type != nameof(LocationType.Street)))
            chain.Add(new MapChainItemDto(nameof(LocationType.Street), place.Name, null));

        MapSuggestionDto? street = null;
        if (chain.Any(c => c.Type == nameof(LocationType.Street)))
        {
            var streetPlace = place.Type == nameof(LocationType.Street)
                ? place
                : place with { Type = nameof(LocationType.Street), Name = chain.First(c => c.Type == nameof(LocationType.Street)).Name };
            street = await ToSuggestionAsync(streetPlace, countryCode, language, ct, chain);
        }

        return new ReverseGeocodeDto(true, place.DisplayName, matched, chain, street, ProviderStatus.Ok, Attribution);
    }

    private async Task<MapSuggestionDto> ToSuggestionAsync(
        ProviderPlace place, string countryCode, string language, CancellationToken ct, IReadOnlyList<MapChainItemDto>? chainOverride = null)
    {
        var chain = chainOverride ?? await MatchChainAsync(place.Address, countryCode, ct);
        var type = Enum.Parse<LocationType>(place.Type);

        // Is this exact provider place, or a same-named place under the matched parent, already in the catalog?
        int? existingId = await _db.Locations.AsNoTracking()
            .Where(l => l.ExternalProvider == place.Provider && l.ExternalPlaceId == place.PlaceId && !l.IsArchived)
            .Select(l => (int?)l.Id).FirstOrDefaultAsync(ct);

        if (existingId is null)
        {
            var parentId = chain.LastOrDefault(c => c.MatchedLocationId is not null && c.Type != place.Type)?.MatchedLocationId;
            if (parentId is { } pid)
            {
                var key = LocationTextNormalizer.Normalize(place.Name);
                existingId = await _db.Locations.AsNoTracking()
                    .Where(l => l.ParentLocationId == pid && l.Type == type && l.NormalizedKey == key && l.ApprovalStatus == LocationApprovalStatus.Approved && !l.IsArchived)
                    .Select(l => (int?)l.Id).FirstOrDefaultAsync(ct);
            }
        }

        var evidence = new ProviderEvidence(place.Provider, place.PlaceId, place.Type, place.Name, place.Latitude, place.Longitude, chain);
        return new MapSuggestionDto(
            SuggestionSource.Provider, place.Type, place.Name, place.DisplayName, place.Latitude, place.Longitude,
            existingId, place.Provider, place.PlaceId, chain, _proofs.Protect(evidence), null);
    }

    /// <summary>Walks the provider's address from the governorate down and matches each level, within the level above, to the catalog.</summary>
    internal async Task<List<MapChainItemDto>> MatchChainAsync(IReadOnlyList<ProviderAddressPart> parts, string countryCode, CancellationToken ct)
    {
        var chain = new List<MapChainItemDto>();
        Location? current = null;

        foreach (var part in parts.OrderBy(p => (int)Enum.Parse<LocationType>(p.Type)))
        {
            var type = Enum.Parse<LocationType>(part.Type);
            Location? match = null;

            if (type != LocationType.Street)
                match = await FindByNameAsync(part.Name, type, current?.Path, countryCode, ct);

            chain.Add(new MapChainItemDto(part.Type, part.Name, match?.Id));
            if (match is not null) current = match;
        }

        return chain;
    }

    private async Task<Location?> FindByNameAsync(string name, LocationType type, string? underPath, string countryCode, CancellationToken ct)
    {
        var core = LocationTextNormalizer.NormalizeCore(name);
        if (core.Length == 0) return null;

        var like = "%" + LocationTextNormalizer.EscapeLike(core) + "%";
        var query = _db.Locations.AsNoTracking().Where(l =>
            l.ApprovalStatus == LocationApprovalStatus.Approved && l.IsActive && !l.IsArchived &&
            l.Type == type && l.CountryCode == countryCode &&
            (EF.Functions.Like(l.SearchText, like, "\\") || l.Aliases.Any(a => EF.Functions.Like(a.NormalizedName, like, "\\"))));

        if (underPath is not null)
            query = query.Where(l => l.Path.StartsWith(underPath) && l.Path != underPath);

        var candidates = await query.Include(l => l.Aliases).Take(25).ToListAsync(ct);

        return candidates.FirstOrDefault(l =>
            new[] { l.OfficialName, l.NameAr, l.NameEn, l.NameDe, l.NameTr }.Concat(l.Aliases.Select(a => a.Name))
                .Any(n => LocationTextNormalizer.NormalizeCore(n) == core));
    }

    private async Task<string?> CountryOfAsync(ProviderPlace place, CancellationToken ct)
    {
        // The catalog is single-country today; keep the lookup in one place for when it is not.
        var code = await _db.Locations.AsNoTracking().Where(l => l.Type == LocationType.Country && l.IsActive)
            .OrderBy(l => l.SortOrder).Select(l => l.CountryCode).FirstOrDefaultAsync(ct);
        return code;
    }

    private async Task<LocationPolicySettings> GetSettingsAsync(CancellationToken ct) =>
        await _db.LocationPolicySettings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new LocationPolicySettings();

    private static string NormalizeLanguage(string? language) =>
        language?.ToLowerInvariant() switch { "ar" => "ar", "de" => "de", "tr" => "tr", _ => "en" };

    private static string NameOf(LocationNodeDto n, string language) => language switch
    {
        "ar" => string.IsNullOrWhiteSpace(n.NameAr) ? n.NameEn : n.NameAr,
        "de" => !string.IsNullOrWhiteSpace(n.NameDe) ? n.NameDe! : n.NameEn,
        "tr" => !string.IsNullOrWhiteSpace(n.NameTr) ? n.NameTr! : string.IsNullOrWhiteSpace(n.NameEn) ? n.NameAr : n.NameEn,
        _ => string.IsNullOrWhiteSpace(n.NameEn) ? n.NameAr : n.NameEn
    };

    private static string DisplayName(LocationDto l, string language) => language switch
    {
        "ar" => string.IsNullOrWhiteSpace(l.NameAr) ? l.NameEn : l.NameAr,
        "de" => !string.IsNullOrWhiteSpace(l.NameDe) ? l.NameDe! : l.NameEn,
        "tr" => !string.IsNullOrWhiteSpace(l.NameTr) ? l.NameTr! : string.IsNullOrWhiteSpace(l.NameEn) ? l.NameAr : l.NameEn,
        _ => string.IsNullOrWhiteSpace(l.NameEn) ? l.NameAr : l.NameEn
    };
}
