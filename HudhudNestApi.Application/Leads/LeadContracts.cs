using HudhudNestApi.Domain.Leads;

namespace HudhudNestApi.Application.Leads;

/// <summary>Body of POST /api/public-leads. Everything is validated again on the server.</summary>
public sealed class SubmitPublicLeadRequest
{
    /// <summary>Generated once per form (a GUID or similar, 16-64 chars) and reused by retries.</summary>
    public string? IdempotencyKey { get; set; }
    public LeadKind Kind { get; set; }
    public string? FullName { get; set; }

    /// <summary>Country dial code such as "+963" or "963".</summary>
    public string? PhoneCountryCode { get; set; }

    /// <summary>The national number, with or without spaces and a leading zero.</summary>
    public string? Phone { get; set; }
    public LeadPreferredContact PreferredContact { get; set; } = LeadPreferredContact.Phone;
    public string? Email { get; set; }
    public LeadContactTime ContactTime { get; set; }
    public int? GovernorateId { get; set; }
    public int? DistrictId { get; set; }
    public int? NeighborhoodId { get; set; }
    public Guid? PropertyId { get; set; }
    public int? PropertyTypeId { get; set; }
    public decimal? BudgetMin { get; set; }
    public decimal? BudgetMax { get; set; }
    public string? CurrencyCode { get; set; }
    public string? Details { get; set; }
    public int? PersonsCount { get; set; }
    public int? RentMonths { get; set; }
    public string? Language { get; set; }

    /// <summary>Must be true: consent to use the contact data to process and follow up the request.</summary>
    public bool PrivacyConsent { get; set; }

    /// <summary>Optional; never required.</summary>
    public bool MarketingConsent { get; set; }

    /// <summary>The privacy-policy version the visitor saw (recorded as consent evidence; max 64 chars).</summary>
    public string? PolicyVersion { get; set; }

    /// <summary>Hidden trap field: a real person never fills it.</summary>
    public string? Website { get; set; }

    /// <summary>Milliseconds between showing the form and sending it.</summary>
    public int? FillMilliseconds { get; set; }

    /// <summary>Challenge token (Cloudflare Turnstile), only needed after a 428 response.</summary>
    public string? ChallengeToken { get; set; }

    /// <summary>Also e-mail the tracking code to <see cref="Email"/> (only sent when a real mail provider is configured).</summary>
    public bool EmailTrackingCode { get; set; }
}

/// <summary>
/// What a visitor gets back after sending a request. <paramref name="TrackingCode"/> is the secret for following it without an
/// account: it appears here once, on the first successful submit, and nowhere else (null for a repeat of the same form, when tracking
/// is not configured, and for requests from signed-in users, who follow them under "my requests").
/// </summary>
public sealed record PublicLeadResultDto(string ReferenceCode, bool Duplicate, string? TrackingCode = null);

/// <summary>
/// One request as its owner sees it. The state is the same derived value administrators see. No office is named and nothing here
/// says which office did what. <paramref name="AllowedActions"/> are the answers the customer may give right now.
/// </summary>
public sealed record PublicLeadTrackingDto(
    string ReferenceCode, LeadKind Kind, DateTime CreatedAt, LeadLifecycleState State, DateTime? GraceEndsAt, DateTime? ClosedAt,
    IReadOnlyList<LeadCustomerOutcome> AllowedActions, bool StillFollowing);

public sealed record MyPublicLeadDto(
    Guid LeadId, string ReferenceCode, LeadKind Kind, DateTime CreatedAt, LeadLifecycleState State, DateTime? GraceEndsAt, DateTime? ClosedAt,
    IReadOnlyList<LeadCustomerOutcome> AllowedActions, bool StillFollowing);

public sealed record TrackPublicLeadRequest(string? ReferenceCode, string? TrackingCode);

public sealed record TrackPublicLeadActionRequest(string? ReferenceCode, string? TrackingCode, LeadCustomerOutcome Action, string? Note);

public sealed record MyPublicLeadActionRequest(LeadCustomerOutcome Action, string? Note);

public sealed record OfficeLeadFilter(
    LeadAssignmentStatus? Status, LeadKind? Kind, int? GovernorateId, int? DistrictId, int? NeighborhoodId,
    DateTime? FromUtc, DateTime? ToUtc, string? Search, int Page, int PageSize);

public sealed record OfficeLeadListItemDto(
    Guid AssignmentId, string ReferenceCode, LeadKind Kind, string CustomerName, LeadPreferredContact PreferredContact,
    int? GovernorateId, int? DistrictId, int? NeighborhoodId, decimal? BudgetMin, decimal? BudgetMax, string? CurrencyCode,
    LeadAssignmentStatus Status, DateTime ReceivedAt, Guid? PropertyId, int? PropertyTypeId = null, string? DetailsPreview = null);

public sealed record OfficeLeadStatsDto(
    int Total, int New, int Viewed, int Contacted, int InProgress, int Completed, int ClosedNoResult);

public sealed record LeadPropertyRefDto(Guid Id, string Title);

public sealed record OfficeLeadNoteDto(Guid Id, string Text, LeadContactOutcome Outcome, DateTime CreatedAt, bool IsMine);

public sealed record OfficeLeadHistoryDto(LeadAssignmentStatus From, LeadAssignmentStatus To, LeadContactOutcome Outcome, DateTime At);

/// <summary>
/// One request as the assigned office sees it. Other offices are reduced to a count (policy of version 1: names of
/// competing offices are not shared). Internal notes are this office's own and never leave it.
/// </summary>
public sealed record OfficeLeadDetailDto(
    Guid AssignmentId, string ReferenceCode, LeadKind Kind, string CustomerName, string Phone, LeadPreferredContact PreferredContact,
    string? Email, LeadContactTime ContactTime, int? GovernorateId, int? DistrictId, int? NeighborhoodId, int? PropertyTypeId,
    decimal? BudgetMin, decimal? BudgetMax, string? CurrencyCode, string? Details, int? PersonsCount, int? RentMonths,
    LeadAssignmentStatus Status, LeadContactOutcome LastOutcome, DateTime ReceivedAt, DateTime? ViewedAt, DateTime? FirstContactedAt,
    LeadPropertyRefDto? Property, int OtherOfficesCount, bool IsAccountRequest,
    IReadOnlyList<OfficeLeadNoteDto> Notes, IReadOnlyList<OfficeLeadHistoryDto> History, bool PersonalDataErased = false,
    bool LeadClosed = false, bool MaybeCompletedElsewhere = false, bool AwaitingCustomerConfirmation = false);

public sealed record AdminLeadFilter(
    string? Reference, LeadKind? Kind, LeadStatus? Status, int? GovernorateId, int? DistrictId, int? NeighborhoodId,
    bool? AccountOnly, bool Unhandled, DateTime? FromUtc, DateTime? ToUtc, int Page, int PageSize);

public sealed record AdminLeadListItemDto(
    Guid LeadId, string ReferenceCode, LeadKind Kind, string CustomerName, string Phone, int? GovernorateId, int? DistrictId,
    int? NeighborhoodId, LeadStatus Status, bool IsAccountRequest, DateTime CreatedAt, int OfficesCount, int ViewedCount,
    int ContactedCount, int Rounds, bool IsUnhandled, bool PersonalDataErased = false,
    bool ResponseOverdue = false, DateTime? ResponseTargetAt = null, int EscalationRounds = 0, LeadEscalationOutcome? LastEscalationOutcome = null,
    LeadLifecycleState LifecycleState = LeadLifecycleState.NotViewed);

public sealed record AdminLeadOfficeDto(
    Guid AssignmentId, Guid AgencyId, string AgencyName, LeadAssignmentStatus Status, LeadMatchLevel MatchLevel, int Rank, int Round,
    DateTime AssignedAt, DateTime? ViewedAt, DateTime? FirstContactedAt, DateTime? NotifiedAt, int NotifyAttempts, string? NotifyLastError);

public sealed record AdminLeadDetailDto(
    Guid LeadId, string ReferenceCode, LeadKind Kind, string CustomerName, string Phone, LeadPreferredContact PreferredContact,
    string? Email, LeadContactTime ContactTime, int? GovernorateId, int? DistrictId, int? NeighborhoodId, int? PropertyTypeId,
    decimal? BudgetMin, decimal? BudgetMax, string? CurrencyCode, string? Details, int? PersonsCount, int? RentMonths,
    LeadStatus Status, bool IsAccountRequest, bool MarketingConsent, DateTime CreatedAt, DateTime? DistributedAt, int Rounds,
    LeadPropertyRefDto? Property, IReadOnlyList<AdminLeadOfficeDto> Offices, bool PersonalDataErased = false,
    string? PrivacyPolicyVersion = null, DateTime? MarketingConsentWithdrawnAt = null,
    DateTime? UnhandledSince = null, DateTime? ResponseTargetAt = null, DateTime? ResponseTargetBreachedAt = null,
    int EscalationRounds = 0, DateTime? LastEscalatedAt = null, LeadEscalationOutcome? LastEscalationOutcome = null,
    DateTime? CustomerFollowUpNoticeAt = null,
    LeadLifecycleState LifecycleState = LeadLifecycleState.NotViewed, DateTime? ClosedAt = null, LeadClosedReason? ClosedReason = null,
    LeadCustomerOutcome? CustomerOutcome = null, DateTime? GraceEndsAt = null, DateTime? CompletionReportedAt = null,
    DateTime? CustomerConfirmedContactAt = null, DateTime? CustomerConfirmedCompletionAt = null, DateTime? CompletionDisputedAt = null,
    int ReopenCount = 0, IReadOnlyList<AdminLeadEventDto>? Events = null);

/// <summary>One line of the append-only history of a request. The actor is an internal user id, never shown to offices.</summary>
public sealed record AdminLeadEventDto(
    LeadLifecycleEventType Type, LeadEventSource Source, Guid? ActorUserId, Guid? AgencyId,
    LeadLifecycleState FromState, LeadLifecycleState ToState, string? Reason, DateTime At);

public sealed record AdminLeadReasonRequest(string? Reason);

public sealed record AdminLeadStateResultDto(Guid LeadId, LeadLifecycleState State);

public sealed record AdminLeadCountByPlaceDto(int? GovernorateId, int Count);

public sealed record AdminLeadStatsDto(
    int Days, int TotalLeads, int BuyLeads, int RentLeads, int AccountLeads, int AnonymousLeads, int NoEligibleOffice, int Unhandled,
    int Assignments, int Viewed, int Contacted, int Completed, double ViewRate, double ContactRate, double? AvgFirstContactMinutes,
    IReadOnlyList<AdminLeadCountByPlaceDto> ByGovernorate);

public sealed record AdminOfficeLeadPerformanceDto(
    Guid AgencyId, string AgencyName, int? GovernorateId, int Assigned, int Viewed, int Contacted, int Completed, double ContactRate,
    double? AvgFirstContactMinutes, bool Blocked, string? BlockedReason, DateTime? BlockedAt, bool AcceptsBuy, bool AcceptsRent,
    LeadNotifyMode NotifyMode = LeadNotifyMode.AllAuthorizedMembers, int NotifyEligibleCount = 0, bool NotifyRecipientsCapped = false);

public sealed record RedistributeLeadRequest(IReadOnlyList<Guid>? AgencyIds, int? ExtraCount);

public sealed record RedistributeLeadResultDto(Guid LeadId, int Added, LeadStatus Status);

public sealed record CoverageAreaDto(Guid Id, int GovernorateId, int? DistrictId);

/// <summary>
/// The office's lead settings. <paramref name="NotifyRecipientCount"/> is how many people qualify for a notice right now
/// (before the cap), <paramref name="NotifyRecipientsCapped"/> that more qualify than the cap lets through.
/// </summary>
public sealed record OfficeLeadSettingsDto(
    bool AcceptsBuy, bool AcceptsRent, bool Blocked, IReadOnlyList<CoverageAreaDto> Coverage,
    LeadNotifyMode NotifyMode = LeadNotifyMode.AllAuthorizedMembers, int NotifyRecipientCount = 0, bool NotifyRecipientsCapped = false);


/// <summary>Admin view of how request notices reach people. Booleans and counts only: no key, address, token or name.</summary>
public sealed record LeadChannelStatusDto(
    bool PushConfigured, string EmailProvider, bool CustomerEmailEnabled, bool FrontendUrlIsHttps, bool TrackingKeyConfigured,
    bool EscalationJobEnabled, int OfficesTotal, int OfficesOwnerOnly, int OfficesAllMembers, int OfficesWithPushDevice,
    int RegisteredDevices, int UnnotifiedAssignments, int StuckAssignments, int? OldestUnnotifiedMinutes,
    int CustomerNoticesFailed30Days, int MaxNotifyAttempts, IReadOnlyList<string> Warnings, DateTime GeneratedAt);


/// <summary>
/// One row of the administrator's lifecycle metrics. A request counts once per row, an assignment (an office's copy) once per office.
/// "Confirmed" means the customer said so; "completed by office" is only what an office reported and is never added to confirmed.
/// </summary>
public sealed record AdminLeadMetricsRowDto(
    string Key, int? GovernorateId, Guid? AgencyId, string? Label, int Leads, int Contacted, int OverTarget, int Unhandled,
    int Escalated, int CompletedByOffice, int ConfirmedByCustomer, int CompletedUnconfirmed, int NoLongerNeeded, int ClosedByAdmin,
    int Disputed, int Reopened, int StillOpen, double? AvgFirstViewMinutes, double? AvgFirstContactMinutes);

/// <summary>Governorates where visitors asked and no eligible office existed, newest demand first.</summary>
public sealed record AdminLeadDemandGapDto(int? GovernorateId, int Leads);

public sealed record AdminLeadMetricsDto(
    int Days, DateTime GeneratedAt, AdminLeadMetricsRowDto Overall, IReadOnlyList<AdminLeadMetricsRowDto> ByKind,
    IReadOnlyList<AdminLeadMetricsRowDto> ByGovernorate, IReadOnlyList<AdminLeadMetricsRowDto> ByOffice,
    IReadOnlyList<AdminLeadDemandGapDto> NoOfficeDemand, int ResponseTargetWorkingDays, int UnhandledAfterWorkingDays);
