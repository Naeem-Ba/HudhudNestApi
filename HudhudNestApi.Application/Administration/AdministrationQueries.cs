using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Moderation.Enums;
using HudhudNestApi.Domain.Services.Enums;

namespace HudhudNestApi.Application.Administration;

// Read models of the two regional surfaces. No phone, email or IP address appears in any of them, and nothing about a
// reporter beyond counts: a local administrator may know the people involved.

public sealed record RegionalPage<T>(IReadOnlyList<T> Items, int Page, int PageSize, int Total);

public sealed record RegionalPaging(int Page, int PageSize)
{
    public const int MaxPageSize = 50;
    public const int MaxPage = 10_000;
    public static RegionalPaging Of(int? page, int? pageSize) =>
        new(Math.Clamp(page ?? 1, 1, MaxPage), Math.Clamp(pageSize ?? 20, 1, MaxPageSize));
    public int Skip => (Page - 1) * PageSize;
}

public sealed record ProvincialMeDto(
    Guid? AssignmentId, int? GovernorateId, string? GovernorateNameAr, string? GovernorateNameEn, string? Status,
    DateTime? ActivatedAt, DateTime? ExpiresAt, bool MfaEnrolled, bool MfaVerified, DateTimeOffset? MfaVerifiedAt,
    IReadOnlyList<string> Permissions);

public sealed record RestrictionDto(RestrictionAuthority Authority, RestrictionKind Kind, string ReasonCode, DateTime ImposedAt);

public sealed record RegionalListingDto(
    AdministrativeResourceType Kind, Guid Id, string Title, int? GovernorateId, string? City, bool IsPublished,
    bool IsRestricted, Guid? AgencyId, string? AgencyName, DateTime CreatedAt, uint Version);

/// <summary>
/// AllowedActions is a hint for the screen; the engine checks everything again. OpenReports is null, and the decisions are
/// left out, when the reader has an interest in the listing: nobody learns here that they were reported.
/// </summary>
public sealed record RegionalListingDetailDto(
    RegionalListingDto Listing, string? Description, IReadOnlyList<string> ImageUrls, string OwnerName,
    bool OwnerHasVerifiedContact, IReadOnlyList<RestrictionDto> Restrictions, IReadOnlyList<DecisionDto> Decisions,
    int? OpenReports, IReadOnlyList<string> AllowedActions);

public sealed record RegionalAgencyDto(
    Guid Id, string Name, string Slug, int? GovernorateId, string? City, bool IsActive, AgencyApprovalStatus ApprovalStatus,
    DateTime? ApprovalDecidedAt, bool IsSuspended, DateTime CreatedAt, uint Version);

public sealed record RegionalAgencyDetailDto(
    RegionalAgencyDto Agency, string? Description, string? LicenseNumber, string OwnerName, int MemberCount,
    IReadOnlyList<RestrictionDto> Restrictions, IReadOnlyList<DecisionDto> Decisions, IReadOnlyList<string> AllowedActions);

public sealed record RegionalProviderDto(
    Guid Id, string DisplayName, int? HeadquartersGovernorateId, IReadOnlyList<int> ServiceAreaGovernorateIds,
    ServiceProviderStatus Status, IReadOnlyList<string> Categories, DateTime CreatedAt, uint Version);

public sealed record RegionalReviewDto(Guid Id, int Rating, string? Comment, bool IsHidden, DateTime CreatedAt);

public sealed record RegionalProviderDetailDto(
    RegionalProviderDto Provider, IReadOnlyList<RegionalReviewDto> Reviews, IReadOnlyList<RestrictionDto> Restrictions, IReadOnlyList<DecisionDto> Decisions,
    IReadOnlyList<string> AllowedActions);

public sealed record RegionalApplicationDto(
    Guid Id, string ReferenceNumber, string DisplayName, int? HeadquartersGovernorateId,
    IReadOnlyList<int> RequestedGovernorateIds, IReadOnlyList<string> RequestedCategories,
    ServiceProviderApplicationStatus Status, string Experience, string? CompanyName, string? LicenseNumber,
    DateTime CreatedAt, uint Version, IReadOnlyList<string> AllowedActions);

public sealed record RegionalReportDto(
    Guid Id, string ReferenceNumber, AdministrativeResourceType ListingKind, Guid ListingId, string ListingTitle,
    ListingReportReason Reason, ListingReportStatus Status, ListingReportPriority Priority, DateTime CreatedAt, uint Version);

public sealed record RegionalReportDetailDto(
    RegionalReportDto Report, string? Details, string? InfoRequest, ListingReportOutcome? Outcome, string? ResolutionNote,
    int ReporterTotalReports, int ReporterDismissedReports, int OpenReportsOnListing, IReadOnlyList<string> AllowedActions);

public sealed record RegionalCaseDto(
    Guid Id, AdministrativeResourceType ResourceType, Guid ResourceId, string Title, int? GovernorateId, string Trigger,
    ModerationCaseStatus Status, string? CentralReason, ModerationRiskTier RiskTier, int RiskScore, string RiskSignals,
    DateTime DueAt, bool IsOverdue, bool AssignedToMe, DateTime CreatedAt, uint? Version);

public sealed record DecisionDto(
    Guid Id, string ReferenceNumber, DateTime OccurredAt, string ActorRole, Guid? ActorUserId, int? ScopeGovernorateId, string Action,
    AdministrativeResourceType ResourceType, Guid ResourceId, int? ResourceGovernorateId, string PreviousState, string NewState,
    string ReasonCode, string? Reason, Guid? OverridesDecisionId, bool IsReversed);

public sealed record ReferralDto(
    Guid Id, AdministrativeResourceType ResourceType, Guid ResourceId, Guid UserId, string UserName, int? GovernorateId,
    IReadOnlyList<string> RelationCodes, ConflictReferralOrigin Origin, ConflictReferralStatus Status, string? AttemptedAction,
    DateTime CreatedAt, DateTime? ResolvedAt, uint Version);

public sealed record RegionalDashboardDto(
    int GovernorateId, int OpenCases, int OverdueCases, int CriticalCases, int OpenReports, int HighPriorityReports,
    int PendingAgencies, int SuspendedAgencies, int PendingApplications, int RestrictedListings, int ReferredCases);

public sealed record GovernorateOverviewDto(
    int GovernorateId, string NameAr, string? NameEn, AssignmentDto? Active, int OpenCases, int OverdueCases,
    int OpenReports, int PendingAgencies, DateTime? LastDecisionAt);

public sealed record UnassignedDto(AdministrativeResourceType Type, Guid Id, string Title, string? City, DateTime CreatedAt, uint Version);

public sealed record DecisionFilter(
    int? GovernorateId, Guid? ActorUserId, string? Action, DateTime? FromUtc, DateTime? ToUtc);

public sealed record ListingFilter(AdministrativeResourceType Kind, bool? Published, bool? Restricted, string? Search);
public sealed record AgencyFilter(AgencyApprovalStatus? Approval, bool? Suspended, string? Search);
public sealed record ProviderFilter(ServiceProviderStatus? Status, string? Search);
public sealed record ReportFilter(ListingReportStatus? Status, ListingReportPriority? Priority, bool OpenOnly);
public sealed record CaseFilter(ModerationCaseStatus? Status, ModerationRiskTier? Tier);

/// <summary>Every method applies the scope before any filter, count or ordering. Null means "not there for you".</summary>
public interface IRegionalReader
{
    Task<ProvincialMeDto> GetMeAsync(Guid userId, MfaEvidence mfa, CancellationToken ct = default);
    Task<RegionalDashboardDto> GetDashboardAsync(AdminScope.Governorate scope, CancellationToken ct = default);
    Task<RegionalPage<RegionalListingDto>> ListListingsAsync(AdminScope scope, ListingFilter filter, RegionalPaging paging, CancellationToken ct = default);
    Task<RegionalListingDetailDto?> GetListingAsync(AdminScope scope, AdministrativeResourceType kind, Guid id, CancellationToken ct = default);
    Task<RegionalPage<RegionalAgencyDto>> ListAgenciesAsync(AdminScope scope, AgencyFilter filter, RegionalPaging paging, CancellationToken ct = default);
    Task<RegionalAgencyDetailDto?> GetAgencyAsync(AdminScope scope, Guid id, CancellationToken ct = default);
    Task<RegionalPage<RegionalProviderDto>> ListProvidersAsync(AdminScope scope, ProviderFilter filter, RegionalPaging paging, CancellationToken ct = default);
    Task<RegionalProviderDetailDto?> GetProviderAsync(AdminScope scope, Guid id, CancellationToken ct = default);
    Task<RegionalPage<RegionalApplicationDto>> ListApplicationsAsync(AdminScope scope, ServiceProviderApplicationStatus? status, RegionalPaging paging, CancellationToken ct = default);
    Task<RegionalApplicationDto?> GetApplicationAsync(AdminScope scope, Guid id, CancellationToken ct = default);
    Task<RegionalPage<RegionalReportDto>> ListReportsAsync(AdminScope scope, ReportFilter filter, RegionalPaging paging, CancellationToken ct = default);
    Task<RegionalReportDetailDto?> GetReportAsync(AdminScope scope, Guid id, CancellationToken ct = default);
    Task<RegionalPage<RegionalCaseDto>> ListCasesAsync(AdminScope scope, CaseFilter filter, RegionalPaging paging, CancellationToken ct = default);
    Task<RegionalCaseDto?> GetCaseAsync(AdminScope scope, Guid id, CancellationToken ct = default);
    Task<RegionalPage<DecisionDto>> ListDecisionsAsync(AdminScope scope, DecisionFilter filter, RegionalPaging paging, CancellationToken ct = default);

    // Central only.
    Task<IReadOnlyList<GovernorateOverviewDto>> GetOverviewAsync(AdminScope.Central scope, CancellationToken ct = default);
    Task<RegionalPage<AssignmentDto>> ListAssignmentsAsync(AdminScope.Central scope, int? governorateId, AdministrativeAssignmentStatus? status, RegionalPaging paging, CancellationToken ct = default);
    Task<RegionalPage<RegionalCaseDto>> ListCentralQueueAsync(AdminScope.Central scope, RegionalPaging paging, CancellationToken ct = default);
    Task<RegionalPage<UnassignedDto>> ListUnassignedAsync(AdminScope.Central scope, AdministrativeResourceType type, RegionalPaging paging, CancellationToken ct = default);
    Task<RegionalPage<ReferralDto>> ListReferralsAsync(AdminScope.Central scope, ConflictReferralStatus? status, RegionalPaging paging, CancellationToken ct = default);
}
