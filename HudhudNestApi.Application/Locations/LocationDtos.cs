namespace HudhudNestApi.Application.Locations;

/// <summary>One ancestor (or the place itself) in a breadcrumb.</summary>
public sealed record LocationNodeDto(
    int Id,
    string Type,
    string NameAr,
    string NameEn,
    string? NameDe,
    int? LegacyGovernorateId = null,
    int? LegacyDistrictId = null,
    int? LegacyNeighborhoodId = null,
    string? NameTr = null);

/// <summary>The ids the older parts of the system understand, derived from a place and its ancestors.</summary>
public sealed record LegacyLocationIds(int? GovernorateId, int? DistrictId, int? NeighborhoodId);

public sealed record LocationDto(
    int Id,
    string Type,
    int? ParentId,
    string CountryCode,
    string OfficialName,
    string NameAr,
    string NameEn,
    string? NameDe,
    decimal? Latitude,
    decimal? Longitude,
    IReadOnlyList<LocationNodeDto> Path,
    LegacyLocationIds Legacy,
    string? MatchedAlias = null,
    string? NameTr = null);

public sealed record LocationSearchResultDto(IReadOnlyList<LocationDto> Items, int Total);

/// <summary>Where a suggestion came from and why it can (or cannot) be trusted.</summary>
public static class SuggestionSource
{
    public const string Local = "local";
    public const string Provider = "provider";
}

/// <summary>Status of the external provider for one request; the catalog keeps working whatever it is.</summary>
public static class ProviderStatus
{
    public const string Ok = "ok";
    public const string Disabled = "disabled";
    public const string Unavailable = "unavailable";
    public const string RateLimited = "rate_limited";
    public const string Skipped = "skipped";
}

/// <summary>One level of the address a provider returned, matched to our catalog where we could.</summary>
public sealed record MapChainItemDto(string Type, string Name, int? MatchedLocationId);

public sealed record MapSuggestionDto(
    string Source,
    string Type,
    string Name,
    string DisplayName,
    decimal? Latitude,
    decimal? Longitude,
    int? LocationId,
    string? ExternalProvider,
    string? ExternalPlaceId,
    IReadOnlyList<MapChainItemDto> Chain,
    /// <summary>Server-signed snapshot of a provider result; the only way a provider result can be trusted when it is submitted back.</summary>
    string? Proof,
    decimal? Confidence);

public sealed record MapSearchResultDto(
    IReadOnlyList<MapSuggestionDto> Suggestions,
    string ProviderStatus,
    string? Attribution);

public sealed record ReverseGeocodeDto(
    bool Found,
    string? DisplayName,
    /// <summary>The deepest catalog place the coordinates resolved to, with its ancestors.</summary>
    LocationDto? Matched,
    /// <summary>The address levels the provider returned, from the governorate down; unmatched ones can be proposed as new places.</summary>
    IReadOnlyList<MapChainItemDto> Chain,
    MapSuggestionDto? Street,
    string ProviderStatus,
    string? Attribution);

public sealed record SubmitLocationRequestDto(
    string Type,
    int ParentLocationId,
    string Name,
    string? NameAr,
    string? NameEn,
    string? NameDe,
    decimal? Latitude,
    decimal? Longitude,
    string? Proof,
    Guid? PropertyId);

public sealed record LocationRequestResultDto(
    Guid Id,
    string Status,
    bool AutoApproved,
    string? DecisionCode,
    string? DecisionReason,
    int? LocationId,
    int? DuplicateOfLocationId);

public sealed record LocationRequestDto(
    Guid Id,
    string Type,
    int ParentLocationId,
    IReadOnlyList<LocationNodeDto> ParentPath,
    string ProposedName,
    string? ProposedNameAr,
    string? ProposedNameEn,
    string? ProposedNameDe,
    decimal? Latitude,
    decimal? Longitude,
    string Source,
    string? ExternalProvider,
    string? ExternalPlaceId,
    Guid SubmittedByUserId,
    string? SubmittedByName,
    Guid? PropertyId,
    string Status,
    decimal? ConfidenceScore,
    bool AutoApproved,
    string? DecisionCode,
    string? DecisionReason,
    string? ValidationJson,
    int? DuplicateOfLocationId,
    int? ResultingLocationId,
    Guid? ReviewedByUserId,
    DateTime? ReviewedAt,
    string? ReviewNotes,
    DateTime CreatedAt);

public sealed record LocationAdminDto(
    int Id,
    string Type,
    int? ParentId,
    string CountryCode,
    string OfficialName,
    string NameAr,
    string NameEn,
    string? NameDe,
    decimal? Latitude,
    decimal? Longitude,
    string Source,
    string? ExternalProvider,
    string? ExternalPlaceId,
    string? SourceLicense,
    string VerificationStatus,
    string ApprovalStatus,
    decimal? ConfidenceScore,
    bool AutoApproved,
    string? ApprovalReason,
    bool IsActive,
    bool IsArchived,
    int? MergedIntoLocationId,
    Guid? ImportBatchId,
    int ChildCount,
    int ListingCount,
    IReadOnlyList<string> Aliases,
    IReadOnlyList<LocationNodeDto> Path,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    string? NameTr = null);

public sealed record LocationChangeDto(long Id, int LocationId, string Action, Guid? ActorUserId, string? Reason, string? BeforeJson, string? AfterJson, DateTime At);

public sealed record LocationPolicyDto(
    bool StreetAutoApprovalEnabled,
    decimal StreetAutoApprovalMinScore,
    int MaxAutoApprovalsPerUserPerDay,
    decimal FuzzyDuplicateThreshold,
    bool ExternalLookupEnabled,
    DateTime UpdatedAt);

public sealed record UpdateLocationPolicyDto(
    bool StreetAutoApprovalEnabled,
    decimal StreetAutoApprovalMinScore,
    int MaxAutoApprovalsPerUserPerDay,
    decimal FuzzyDuplicateThreshold,
    bool ExternalLookupEnabled);

public sealed record CreateLocationDto(
    string Type,
    int? ParentLocationId,
    string? CountryCode,
    string NameAr,
    string NameEn,
    string? NameDe,
    string? OfficialName,
    decimal? Latitude,
    decimal? Longitude,
    string? Reason,
    string? NameTr = null);

public sealed record UpdateLocationDto(
    string? OfficialName,
    string? NameAr,
    string? NameEn,
    string? NameDe,
    decimal? Latitude,
    decimal? Longitude,
    bool? ClearCoordinates,
    string? VerificationStatus,
    int? SortOrder,
    string? Reason,
    string? NameTr = null);

public sealed record ReviewLocationRequestDto(string? Notes, string? NameAr, string? NameEn, string? NameDe, int? DuplicateOfLocationId);

public sealed record MergeLocationsDto(int SourceLocationId, int TargetLocationId, string? Reason);

public sealed record MergeLocationsResultDto(int SourceLocationId, int TargetLocationId, int ChildrenMoved, int ListingsMoved, int AliasesAdded);

public sealed record AddAliasDto(string Name, string? Language, string? Kind);

/// <summary>One row of an import file. The parent is either an existing place (ParentLocationId) or the Key of an earlier row of the same file (ParentKey).</summary>
public sealed record ImportLocationRowDto(
    string Key,
    string Type,
    string? ParentKey,
    int? ParentLocationId,
    string NameAr,
    string? NameEn,
    string? NameDe,
    string? OfficialName,
    decimal? Latitude,
    decimal? Longitude,
    string? ExternalProvider,
    string? ExternalPlaceId,
    IReadOnlyList<string>? Aliases,
    string? NameTr = null);

public sealed record ImportLocationsDto(string Name, string Source, string? License, bool DryRun, IReadOnlyList<ImportLocationRowDto> Rows);

public sealed record ImportRowIssueDto(string Key, string Code, string Message);

public sealed record ImportLocationsResultDto(
    Guid? BatchId,
    bool DryRun,
    int RowsTotal,
    int RowsStaged,
    int RowsSkipped,
    IReadOnlyList<ImportRowIssueDto> Issues);

public sealed record LocationSyncReportDto(
    int GovernoratesBefore, int DistrictsBefore, int NeighborhoodsBefore,
    int CountriesCreated, int GovernoratesLinked, int DistrictsLinked, int NeighborhoodsLinked,
    int PropertiesLinked, int PropertiesWithoutLocation, int Unmappable);
