using HudhudNestApi.Domain.Lookups.Entities;

namespace HudhudNestApi.Application.Locations;

/// <summary>Reads of the catalog (public, approved places only unless stated).</summary>
public interface ILocationCatalog
{
    Task<IReadOnlyList<LocationDto>> GetCountriesAsync(CancellationToken ct = default);

    /// <summary>Direct children of a place, or the places of a country when <paramref name="parentId"/> is null.</summary>
    Task<IReadOnlyList<LocationDto>> GetChildrenAsync(int? parentId, string? type, string? countryCode, CancellationToken ct = default);

    /// <summary>Every descendant of a given level under <paramref name="ancestorId"/> (levels may be skipped on the way).</summary>
    Task<IReadOnlyList<LocationDto>> GetDescendantsAsync(int ancestorId, string type, string? query, int limit, CancellationToken ct = default);

    /// <summary>Local autocomplete over every name and alias; ranked, parent-scoped when asked.</summary>
    Task<LocationSearchResultDto> SearchAsync(string query, int? parentId, IReadOnlyList<string>? types, string? countryCode, int limit, CancellationToken ct = default);

    Task<LocationDto?> GetAsync(int id, CancellationToken ct = default);

    /// <summary>The place with every ancestor, root first.</summary>
    Task<IReadOnlyList<LocationNodeDto>> GetHierarchyAsync(int id, CancellationToken ct = default);
}

/// <summary>What a listing needs from a chosen place: it must be selectable, and the old ids and city text follow from it.</summary>
public interface ILocationResolver
{
    Task<ResolvedLocation?> ResolveAsync(int locationId, CancellationToken ct = default);
}

public sealed record ResolvedLocation(
    int LocationId,
    LocationType Type,
    LegacyLocationIds Legacy,
    string? CityNameAr,
    string? CityNameEn,
    string? GovernorateNameAr,
    string? GovernorateNameEn,
    string CountryCode,
    decimal? Latitude,
    decimal? Longitude,
    string? StreetName);

public interface IGeocodingProvider
{
    string Name { get; }

    /// <summary>False when the provider is switched off or not configured; callers then skip it without error.</summary>
    bool IsEnabled { get; }

    Task<ProviderResult<IReadOnlyList<ProviderPlace>>> SearchAsync(string query, string countryCode, string language, CancellationToken ct = default);

    Task<ProviderResult<ProviderPlace?>> ReverseAsync(decimal latitude, decimal longitude, string language, CancellationToken ct = default);
}

public sealed record ProviderResult<T>(T Value, string Status, bool FromCache = false);

/// <summary>A place as a provider describes it, already reduced to the catalog's vocabulary.</summary>
public sealed record ProviderPlace(
    string Provider,
    string PlaceId,
    string Type,
    string Name,
    string DisplayName,
    decimal Latitude,
    decimal Longitude,
    IReadOnlyList<ProviderAddressPart> Address,
    string? License);

public sealed record ProviderAddressPart(string Type, string Name);

/// <summary>The hybrid engine: catalog first, then the provider, merged without duplicates.</summary>
public interface ILocationEngine
{
    Task<MapSearchResultDto> SearchMapAsync(string query, int? parentId, string countryCode, string language, bool includeProvider, CancellationToken ct = default);

    Task<ReverseGeocodeDto> ReverseAsync(decimal latitude, decimal longitude, string language, CancellationToken ct = default);
}

public interface ILocationRequestService
{
    Task<LocationRequestResultDto> SubmitAsync(Guid userId, SubmitLocationRequestDto request, CancellationToken ct = default);

    Task<IReadOnlyList<LocationRequestDto>> GetMineAsync(Guid userId, CancellationToken ct = default);
}

public interface ILocationAdminService
{
    Task<(IReadOnlyList<LocationRequestDto> Items, int Total)> GetRequestsAsync(string? status, string? type, int page, int pageSize, CancellationToken ct = default);

    Task<LocationRequestResultDto> ApproveAsync(Guid requestId, Guid adminId, ReviewLocationRequestDto review, CancellationToken ct = default);
    Task<LocationRequestResultDto> RejectAsync(Guid requestId, Guid adminId, ReviewLocationRequestDto review, CancellationToken ct = default);
    Task<LocationRequestResultDto> NeedsCorrectionAsync(Guid requestId, Guid adminId, ReviewLocationRequestDto review, CancellationToken ct = default);
    Task<LocationRequestResultDto> MarkDuplicateAsync(Guid requestId, Guid adminId, ReviewLocationRequestDto review, CancellationToken ct = default);

    Task<(IReadOnlyList<LocationAdminDto> Items, int Total)> ListAsync(int? parentId, string? type, string? query, string? approval, bool includeArchived, int page, int pageSize, CancellationToken ct = default);
    Task<LocationAdminDto> GetAsync(int id, CancellationToken ct = default);
    Task<LocationAdminDto> CreateAsync(Guid adminId, CreateLocationDto dto, CancellationToken ct = default);
    Task<LocationAdminDto> UpdateAsync(Guid adminId, int id, UpdateLocationDto dto, CancellationToken ct = default);
    Task<LocationAdminDto> SetActiveAsync(Guid adminId, int id, bool active, string? reason, CancellationToken ct = default);
    Task<LocationAdminDto> SetArchivedAsync(Guid adminId, int id, bool archived, string? reason, CancellationToken ct = default);
    Task<LocationAdminDto> AddAliasAsync(Guid adminId, int id, AddAliasDto alias, CancellationToken ct = default);
    Task<LocationAdminDto> RemoveAliasAsync(Guid adminId, int id, string name, CancellationToken ct = default);
    Task<MergeLocationsResultDto> MergeAsync(Guid adminId, MergeLocationsDto dto, CancellationToken ct = default);
    Task<IReadOnlyList<LocationChangeDto>> GetChangesAsync(int? locationId, int take, CancellationToken ct = default);

    Task<LocationPolicyDto> GetPolicyAsync(CancellationToken ct = default);
    Task<LocationPolicyDto> UpdatePolicyAsync(Guid adminId, UpdateLocationPolicyDto dto, CancellationToken ct = default);

    Task<ImportLocationsResultDto> ImportAsync(Guid adminId, ImportLocationsDto dto, CancellationToken ct = default);
    Task<int> CommitImportAsync(Guid adminId, Guid batchId, CancellationToken ct = default);
    Task<int> RollbackImportAsync(Guid adminId, Guid batchId, CancellationToken ct = default);
}

/// <summary>Keeps the old Governorates/Districts/Neighborhoods tables and the catalog in step.</summary>
public interface ILocationLegacySync
{
    /// <summary>Idempotent: creates the missing catalog rows for legacy rows and fills Properties.LocationId. Safe to run on every start.</summary>
    Task<LocationSyncReportDto> SyncAllAsync(CancellationToken ct = default);

    /// <summary>Ensures one legacy district/neighborhood has its catalog row (used when an old flow creates one).</summary>
    Task EnsureForLegacyDistrictAsync(int districtId, CancellationToken ct = default);
    Task EnsureForLegacyNeighborhoodAsync(int neighborhoodId, CancellationToken ct = default);
}
