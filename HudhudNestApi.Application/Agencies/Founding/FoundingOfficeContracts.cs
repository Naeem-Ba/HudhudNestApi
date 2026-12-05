using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;

namespace HudhudNestApi.Application.Agencies.Founding;

// Administrator-side contracts for the Founding Office badge. None of these is exposed publicly: the public pages only
// carry a plain "is a founding office" flag (see AgencyDto, AgencyDirectoryItemDto, AgencyListingBadgeDto).

/// <summary>Headline numbers. All computed by the server in a few aggregate queries.</summary>
public sealed record FoundingOfficeStatisticsDto(
    /// <summary>Offices holding the badge now.</summary>
    int CurrentCount,
    /// <summary>Offices that have ever held it (each office once, however many times it was granted).</summary>
    int HistoricalCount,
    /// <summary>Withdrawals ever recorded.</summary>
    int RevocationCount,
    /// <summary>Governorates where at least one office holds the badge now.</summary>
    int ProvincesWithOffices,
    /// <summary>Offices granted the badge in the last 30 days.</summary>
    int GrantedLast30Days,
    /// <summary>Of <see cref="CurrentCount"/>, offices with no governorate on record.</summary>
    int UnclassifiedCurrentCount);

/// <summary>
/// One governorate. <c>GovernorateId</c> is null only for the single "unclassified" row that collects offices with no
/// governorate on record. Current counts follow the office's governorate NOW; historical and withdrawn counts follow
/// the governorate recorded when the grant or withdrawal happened.
/// </summary>
public sealed record FoundingOfficeProvinceDto(
    int? GovernorateId,
    string? NameAr,
    string? NameEn,
    string? NameDe,
    string? NameTr,
    int CurrentCount,
    int GrantedHistoricalCount,
    int RevokedCount,
    /// <summary>Share of all current founding offices, 0 to 100 with one decimal. 0 when there are none.</summary>
    double PercentOfTotal,
    /// <summary>The administrator's guidance, or null. Advisory: it never limits a grant.</summary>
    int? TargetCount,
    /// <summary>NoTarget, Below, Met or Exceeded.</summary>
    string TargetState,
    /// <summary>Offices still wanted to reach the target; 0 when met or exceeded; null without a target.</summary>
    int? Remaining);

public static class FoundingOfficeTargetStates
{
    public const string NoTarget = "NoTarget";
    public const string Below = "Below";
    public const string Met = "Met";
    public const string Exceeded = "Exceeded";

    public static string Of(int? target, int current)
        => target is null ? NoTarget : current < target ? Below : current == target ? Met : Exceeded;
}

public sealed record FoundingOfficeDistrictDto(
    int? DistrictId,
    string? NameAr,
    string? NameEn,
    string? NameDe,
    string? NameTr,
    int CurrentCount);

public sealed record FoundingOfficeProvinceDetailDto(
    FoundingOfficeProvinceDto Province,
    IReadOnlyList<FoundingOfficeDistrictDto> Districts);

/// <summary>One office in the founding offices table.</summary>
public sealed record FoundingOfficeListItemDto(
    Guid AgencyId,
    string Slug,
    string Name,
    string? LogoUrl,
    int? GovernorateId,
    int? DistrictId,
    /// <summary>The free-text city the office typed. Shown for reference only; never used to group or filter.</summary>
    string? City,
    bool OfficeIsActive,
    AgencyVerificationStatus VerificationStatus,
    FoundingOfficeBadgeStatus BadgeStatus,
    DateTime GrantedAt,
    DateTime FirstGrantedAt,
    Guid GrantedByUserId,
    string GrantedByName,
    int? GrantedGovernorateId,
    int GrantCount,
    DateTime? RevokedAt,
    string? RevokedByName,
    string? RevocationReason);

public enum FoundingOfficeSort
{
    GrantedAtDesc = 0,
    GrantedAtAsc = 1,
    NameAsc = 2,
}

public sealed record FoundingOfficeFilter(
    string? Search = null,
    int? GovernorateId = null,
    bool UnclassifiedOnly = false,
    int? DistrictId = null,
    FoundingOfficeBadgeStatus? Status = null,
    FoundingOfficeSort Sort = FoundingOfficeSort.GrantedAtDesc,
    int Page = 1,
    int PageSize = 20);

/// <summary>One history row.</summary>
public sealed record FoundingOfficeHistoryItemDto(
    Guid Id,
    FoundingOfficeEventType Type,
    Guid AgencyId,
    string OfficeName,
    string OfficeNameAtTime,
    Guid ActorUserId,
    string ActorName,
    int? GovernorateIdAtTime,
    int? DistrictIdAtTime,
    string? Reason,
    DateTime CreatedAt);

public sealed record FoundingOfficeHistoryFilter(
    Guid? AgencyId = null,
    FoundingOfficeEventType? Type = null,
    int? GovernorateId = null,
    int Page = 1,
    int PageSize = 20);

/// <summary>What the grant dialog shows before the administrator confirms.</summary>
public sealed record FoundingOfficeEligibilityDto(
    Guid AgencyId,
    string Name,
    string Slug,
    string? LogoUrl,
    int? GovernorateId,
    int? DistrictId,
    string? City,
    bool IsActive,
    AgencyVerificationStatus VerificationStatus,
    FoundingOfficeBadgeStatus? BadgeStatus,
    bool Eligible,
    /// <summary>Stable codes of the failed conditions (AGENCY_NOT_ACTIVE, AGENCY_NOT_VERIFIED).</summary>
    IReadOnlyList<string> Blockers,
    /// <summary>False when the office has no governorate on record: it can be granted, as "unclassified".</summary>
    bool ProvinceKnown,
    int ProvinceCurrentCount,
    int? ProvinceTargetCount,
    /// <summary>True when this grant would take the governorate past its target. A notice only: it never blocks.</summary>
    bool WouldExceedTarget);

public sealed record FoundingOfficeChangeResultDto(
    Guid AgencyId,
    FoundingOfficeBadgeStatus BadgeStatus,
    DateTime ChangedAt,
    /// <summary>True when the office was already in the requested state: nothing was written (a repeated request).</summary>
    bool AlreadyApplied,
    int? GovernorateId,
    /// <summary>After a grant: the governorate is past its advisory target. A notice, never a refusal.</summary>
    bool ExceedsRegionalTarget);

/// <summary>Write side. Tracked aggregates for the commands; every read lives in <see cref="IFoundingOfficeReader"/>.</summary>
public interface IFoundingOfficeRepository
{
    Task<FoundingOfficeBadge?> GetBadgeForUpdateAsync(Guid agencyId, CancellationToken ct = default);
    Task AddBadgeAsync(FoundingOfficeBadge badge, CancellationToken ct = default);
    Task AddEventAsync(FoundingOfficeEvent history, CancellationToken ct = default);
    Task<FoundingOfficeRegionalTarget?> GetTargetForUpdateAsync(int governorateId, CancellationToken ct = default);
    Task AddTargetAsync(FoundingOfficeRegionalTarget target, CancellationToken ct = default);
    Task<bool> GovernorateExistsAsync(int governorateId, CancellationToken ct = default);
    /// <summary>Badges active now whose office is in this governorate (current location).</summary>
    Task<int> CountActiveInGovernorateAsync(int governorateId, CancellationToken ct = default);
    Task<int?> GetTargetCountAsync(int governorateId, CancellationToken ct = default);
}

/// <summary>Untracked projections. Constant number of database commands per call (no per-row queries).</summary>
public interface IFoundingOfficeReader
{
    Task<FoundingOfficeStatisticsDto> GetStatisticsAsync(DateTime nowUtc, CancellationToken ct = default);

    /// <summary>
    /// Every active governorate, including those with no founding office (zeros), plus an "unclassified" row only when
    /// offices with no governorate hold or held the badge. Search matches the name in any language; sort is by
    /// <paramref name="sortBy"/> ("count", "name", "granted", "revoked", "remaining").
    /// </summary>
    Task<IReadOnlyList<FoundingOfficeProvinceDto>> GetProvincesAsync(
        string? search, string sortBy, bool descending, bool onlyWithTarget, CancellationToken ct = default);

    Task<FoundingOfficeProvinceDetailDto?> GetProvinceDetailAsync(int governorateId, CancellationToken ct = default);

    Task<PagedResult<FoundingOfficeListItemDto>> SearchAsync(FoundingOfficeFilter filter, CancellationToken ct = default);

    Task<PagedResult<FoundingOfficeHistoryItemDto>> GetHistoryAsync(FoundingOfficeHistoryFilter filter, CancellationToken ct = default);

    Task<FoundingOfficeEligibilityDto?> GetEligibilityAsync(Guid agencyId, CancellationToken ct = default);

    /// <summary>True when the office holds the badge now. One indexed lookup, for the public office page.</summary>
    Task<bool> IsFoundingOfficeAsync(Guid agencyId, CancellationToken ct = default);
}
