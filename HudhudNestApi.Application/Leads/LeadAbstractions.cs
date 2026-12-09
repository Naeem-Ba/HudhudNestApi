using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Leads;
using HudhudNestApi.Domain.Agencies.Entities;

namespace HudhudNestApi.Application.Leads;

/// <summary>What the matcher needs: the kind and the place, nothing about the visitor.</summary>
public sealed record LeadMatchRequest(LeadKind Kind, int GovernorateId, int? DistrictId, int? NeighborhoodId);

public sealed record LeadOfficeMatch(Guid AgencyId, LeadMatchLevel Level);

/// <summary>The fields of a listing a lead can derive its place from. A short stay is not a lead target.</summary>
public sealed record LeadPropertyInfo(
    Guid Id, string Title, Guid? AgencyId, bool IsOnMarket, bool AllowsBuy, bool AllowsRent,
    int? GovernorateId, int? DistrictId, int? NeighborhoodId, int? PropertyTypeId, string CurrencyCode, Guid? OwnerId = null);

/// <summary>What the office owner's notification needs; never the visitor's personal data.</summary>
public sealed record LeadNotificationTarget(
    Guid AssignmentId, Guid LeadId, Guid AgencyId, string AgencyName, Guid OwnerUserId, string ReferenceCode, LeadKind Kind, int Attempts,
    LeadNotifyMode NotifyMode);

/// <summary>
/// The people of one office who are told about a lead: <see cref="UserIds"/> in a fixed order (owner first, then by date of
/// joining, then id), at most the cap; <see cref="EligibleTotal"/> is how many qualified before the cap was applied.
/// </summary>
public sealed record LeadRecipients(IReadOnlyList<Guid> UserIds, int EligibleTotal);

/// <summary>What the escalation job needs to know about a request's assignments, in one small query.</summary>
/// <summary>What a notice to one office needs: the office, its owner and notify mode. Never the customer's data.</summary>
public sealed record LeadOfficeContact(Guid AssignmentId, Guid AgencyId, Guid OwnerUserId, LeadNotifyMode NotifyMode);

public sealed record LeadCustomerNoticeStats(int Sent, int Failed, DateTime? LastFailedAt);

public sealed record LeadEscalationFacts(int TotalAssignments, bool AnyViewed, bool AnyContacted, bool AnyCompleted);

/// <summary>
/// Tells the customer that we are still following the request. The signed-in customer gets an in-app notice; a visitor gets an
/// e-mail only when they left a valid address and a real mail provider is configured. A failure is reported, never thrown.
/// </summary>
public enum LeadCustomerNoticeResult
{
    /// <summary>A channel delivered.</summary>
    Delivered = 1,

    /// <summary>There is no channel to use (no account, no valid e-mail, or no real mail provider). The tracking page shows the same text.</summary>
    NoChannel = 2,

    /// <summary>A channel exists but failed; the next pass tries again.</summary>
    Failed = 3,
}

/// <summary>The notices the customer can get about their own request. Same words in every channel; none promises an answer.</summary>
public enum LeadCustomerNoticeKind
{
    StillFollowing = 1,

    /// <summary>An office reported completion: asks the customer to confirm, and says what happens if they do not.</summary>
    ConfirmCompletion = 2,

    /// <summary>Closed after the grace period on the office's word, without the customer's confirmation.</summary>
    ClosedUnconfirmed = 3,
}

/// <summary>The few facts a customer notice needs. The tracking code is never one of them.</summary>
public sealed record LeadCustomerNoticeContext(Guid LeadId, string ReferenceCode, Guid? UserId, string? Email, string Language, int GraceDays = 0);

/// <summary>E-mail that carries the tracking code. The code lives only in this object and the message; it is never logged or stored.</summary>
public sealed record LeadTrackingCodeMail(Guid LeadId, string ReferenceCode, string Email, string Language, string Code);

public interface ILeadCustomerNotifier
{
    /// <summary>Sends the tracking code by e-mail, and only by e-mail (never as an in-app notice, which is stored). NoChannel without a real mail provider.</summary>
    Task<LeadCustomerNoticeResult> SendTrackingCodeAsync(LeadTrackingCodeMail mail, CancellationToken ct = default);

    Task<LeadCustomerNoticeResult> SendAsync(LeadCustomerNoticeKind kind, LeadCustomerNoticeContext context, CancellationToken ct = default);
}

public interface ILeadRepository
{
    /// <summary>
    /// Requests the escalation job should look at next: not erased, created after <paramref name="createdAfter"/>, not checked since
    /// <paramref name="checkedBefore"/>, with no contact reported and no completion, and with something left to do. Least recently
    /// checked first, so every request gets its turn.
    /// </summary>
    Task<IReadOnlyList<Guid>> GetEscalationCandidateIdsAsync(DateTime createdAfter, DateTime checkedBefore, int maxRounds, int take, CancellationToken ct = default);

    Task<LeadEscalationFacts> GetEscalationFactsAsync(Guid leadId, CancellationToken ct = default);

    /// <summary>True when an event of this type was already written for the request since <paramref name="since"/> (double-click guard).</summary>
    /// <summary>Requests whose completion or closure happened after <paramref name="since"/> (newest first, data not erased): the ones whose notices the repair pass re-checks.</summary>
    Task<IReadOnlyList<Guid>> GetRecentLifecycleLeadIdsAsync(DateTime since, int take, CancellationToken ct = default);

    /// <summary>How many times a customer notice of this kind went out (or had no channel) and failed for one request, and when it last failed.</summary>
    Task<LeadCustomerNoticeStats> GetCustomerNoticeStatsAsync(Guid leadId, string kind, CancellationToken ct = default);

    Task<bool> HasRecentLifecycleEventAsync(Guid leadId, LeadLifecycleEventType type, DateTime since, CancellationToken ct = default);

    /// <summary>Appends one row to the request's history. History rows are never updated or removed.</summary>
    Task AddLifecycleEventAsync(LeadLifecycleEvent lifecycleEvent, CancellationToken ct = default);

    /// <summary>Every assignment of the request, tracked, so a closure or reopening changes them in the same transaction.</summary>
    Task<IReadOnlyList<LeadAssignment>> GetAssignmentsOfLeadForUpdateAsync(Guid leadId, CancellationToken ct = default);

    /// <summary>Open requests whose grace period ended (the customer did not answer).</summary>
    Task<IReadOnlyList<Guid>> GetGraceExpiredLeadIdsAsync(DateTime utcNow, int take, CancellationToken ct = default);

    /// <summary>Open requests where an office reported completion but no grace period was started (a crash between the two writes).</summary>
    Task<IReadOnlyList<Guid>> GetCompletedWithoutGraceLeadIdsAsync(int take, CancellationToken ct = default);

    /// <summary>The office behind an assignment, with what is needed to find the people to tell (see <see cref="GetNotificationRecipientsAsync"/>).</summary>
    Task<LeadOfficeContact?> GetAssignmentContactAsync(Guid assignmentId, CancellationToken ct = default);

    Task<PublicLead?> GetByReferenceAsync(string referenceCode, CancellationToken ct = default);
    Task<PublicLead?> FindLeadAsync(Guid leadId, CancellationToken ct = default);
    Task<PublicLead?> GetByIdempotencyKeyAsync(string key, CancellationToken ct = default);
    Task<PublicLead?> FindRecentDuplicateAsync(string phoneE164, LeadKind kind, Guid? propertyId, int? governorateId, DateTime since, CancellationToken ct = default);
    Task<int> CountByClientSinceAsync(string clientKeyHash, DateTime since, CancellationToken ct = default);
    Task<int> CountByPhoneSinceAsync(string phoneE164, DateTime since, CancellationToken ct = default);
    Task<bool> ReferenceExistsAsync(string referenceCode, CancellationToken ct = default);
    Task<LeadPropertyInfo?> GetPropertyInfoAsync(Guid propertyId, CancellationToken ct = default);

    /// <summary>True when the governorate exists and the district / neighbourhood (when given) belong to it, in order.</summary>
    Task<bool> IsPlaceChainValidAsync(int governorateId, int? districtId, int? neighborhoodId, CancellationToken ct = default);
    Task<bool> PropertyTypeExistsAsync(int propertyTypeId, CancellationToken ct = default);

    Task AddLeadAsync(PublicLead lead, CancellationToken ct = default);
    Task AddAssignmentAsync(LeadAssignment assignment, CancellationToken ct = default);
    Task<PublicLead?> GetLeadForUpdateAsync(Guid leadId, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> GetAssignedAgencyIdsAsync(Guid leadId, CancellationToken ct = default);

    /// <summary>Active administrators: who is told when a request finds no office.</summary>
    Task<IReadOnlyList<Guid>> ListAdminIdsAsync(CancellationToken ct = default);

    /// <summary>The caller's own assignment, only if it belongs to <paramref name="agencyId"/>; null otherwise (never another office's).</summary>
    Task<LeadAssignment?> GetAssignmentOfAgencyForUpdateAsync(Guid assignmentId, Guid agencyId, CancellationToken ct = default);
    Task AddNoteAsync(LeadAssignmentNote note, CancellationToken ct = default);
    Task AddStatusEventAsync(LeadStatusEvent statusEvent, CancellationToken ct = default);

    /// <summary>
    /// Who in the office is told about a lead. <see cref="LeadNotifyMode.OwnerOnly"/>: the owner (when the account is usable).
    /// <see cref="LeadNotifyMode.AllAuthorizedMembers"/>: the owner plus every member of the office whose account is not deleted,
    /// banned or locked. Membership is read from the account's own agency, never from a request. Deterministic, capped at
    /// <paramref name="cap"/>; never another office's people.
    /// </summary>
    Task<LeadRecipients> GetNotificationRecipientsAsync(Guid agencyId, Guid ownerUserId, LeadNotifyMode mode, int cap, CancellationToken ct = default);

    Task<IReadOnlyList<LeadNotificationTarget>> GetUnnotifiedAsync(Guid? leadId, int maxAttempts, DateTime createdBefore, int take, CancellationToken ct = default);
    Task<LeadAssignment?> GetAssignmentForUpdateAsync(Guid assignmentId, CancellationToken ct = default);

    Task<IReadOnlyList<AgencyCoverageArea>> GetCoverageAreasAsync(Guid agencyId, CancellationToken ct = default);
    Task AddCoverageAreaAsync(AgencyCoverageArea area, CancellationToken ct = default);
    Task<AgencyCoverageArea?> GetCoverageAreaAsync(Guid agencyId, Guid areaId, CancellationToken ct = default);
    void RemoveCoverageArea(AgencyCoverageArea area);
    Task<bool> DistrictBelongsToGovernorateAsync(int districtId, int governorateId, CancellationToken ct = default);
}

/// <summary>Finds the offices a lead goes to. One implementation, one rule set; tests drive it against a real database.</summary>
public interface ILeadOfficeMatcher
{
    /// <summary>Best offices for the place, strongest match first, never one of <paramref name="exclude"/>, at most <paramref name="max"/>.</summary>
    Task<IReadOnlyList<LeadOfficeMatch>> MatchAsync(LeadMatchRequest request, IReadOnlyCollection<Guid> exclude, int max, int minimumCoverage, CancellationToken ct = default);

    /// <summary>Whether this office can take a lead of this kind right now (active, listed, accepting, not blocked).</summary>
    Task<bool> CanReceiveAsync(Guid agencyId, LeadKind kind, CancellationToken ct = default);
}

public interface ILeadClientKey
{
    /// <summary>Keyed hash of the caller address, so abuse limits work without keeping the address.</summary>
    string Hash(string? ipAddress);
}

public interface ILeadChallengeVerifier
{
    bool IsConfigured { get; }
    string? SiteKey { get; }
    Task<bool> VerifyAsync(string? token, string? ipAddress, CancellationToken ct = default);
}

public interface ILeadReader
{
    // Office side. Every method takes the agency of the signed-in member, resolved on the server.
    Task<PagedResult<OfficeLeadListItemDto>> ListForOfficeAsync(Guid agencyId, OfficeLeadFilter filter, CancellationToken ct = default);
    Task<OfficeLeadStatsDto> OfficeStatsAsync(Guid agencyId, CancellationToken ct = default);
    /// <summary>The signed-in customer's own requests, newest first. Only rows with <c>UserId == userId</c>.</summary>
    Task<PagedResult<MyPublicLeadDto>> MyLeadsAsync(Guid userId, int page, int pageSize, CancellationToken ct = default);

    Task<OfficeLeadDetailDto?> OfficeDetailAsync(Guid agencyId, Guid assignmentId, CancellationToken ct = default);

    // Admin side.
    Task<PagedResult<AdminLeadListItemDto>> ListForAdminAsync(AdminLeadFilter filter, DateTime nowUtc, CancellationToken ct = default);
    Task<AdminLeadDetailDto?> AdminDetailAsync(Guid leadId, CancellationToken ct = default);
    Task<AdminLeadStatsDto> AdminStatsAsync(int days, DateTime nowUtc, CancellationToken ct = default);
    Task<PagedResult<AdminOfficeLeadPerformanceDto>> AdminOfficesAsync(string? search, bool blockedOnly, int page, int pageSize, CancellationToken ct = default);

    /// <summary>Lifecycle metrics for a period, by kind, governorate and office. Aggregates only; no names or contact details of customers.</summary>
    Task<AdminLeadMetricsDto> AdminMetricsAsync(int days, DateTime nowUtc, CancellationToken ct = default);

    /// <summary>Counts for the channel check: devices, offices, unsent notices. Numbers only, never a person or an address.</summary>
    Task<LeadChannelCounts> AdminChannelCountsAsync(int maxAttempts, DateTime nowUtc, CancellationToken ct = default);
}

/// <summary>What the server is configured to use, as yes/no and a provider name. Never a key, address or URL value.</summary>
public sealed record LeadChannelConfig(bool PushConfigured, string EmailProvider, bool CustomerEmailEnabled, bool FrontendUrlIsHttps);

/// <summary>Reads configuration for the channel check. Implemented in Infrastructure where the options live.</summary>
public interface ILeadChannelProbe
{
    LeadChannelConfig Describe();
}

public sealed record LeadChannelCounts(
    int OfficesTotal, int OfficesOwnerOnly, int OfficesAllMembers, int OfficesWithPushDevice, int RegisteredDevices,
    int UnnotifiedAssignments, int StuckAssignments, DateTime? OldestUnnotifiedAt, int CustomerNoticesFailed30Days);
