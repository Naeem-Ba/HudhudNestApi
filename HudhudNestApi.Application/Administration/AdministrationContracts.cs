using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Moderation.Enums;
using HudhudNestApi.Domain.Services.Enums;

namespace HudhudNestApi.Application.Administration;

public interface IAdminScopeResolver
{
    /// <summary>
    /// Reads the caller's standing from the database now: account, role, second factor and assignment. Throws a 403 with
    /// a stable code when any of them is missing, whatever the token says and whether or not Redis is reachable.
    /// </summary>
    Task<AdminScope> ResolveAsync(Guid userId, AdminPermission permission, bool provincial, MfaEvidence mfa, CancellationToken ct = default);
}

/// <summary>What the access token proves about the second factor.</summary>
public sealed record MfaEvidence(bool Verified, DateTimeOffset? VerifiedAt);

/// <summary>Where a command came from. The key and correlation id come from headers, never from the body.</summary>
/// <param name="IpAddress">Goes to the general audit log only. Null when the caller writes its own audit row.</param>
public sealed record DecisionContext(string? CorrelationId, DecisionSource Source, Guid? IdempotencyKey, string? IpAddress)
{
    /// <summary>
    /// For the central commands that existed before the engine. They have no key and write their own audit row; the
    /// recorder reads the correlation id from the request.
    /// </summary>
    public static readonly DecisionContext CentralCommand = new(null, DecisionSource.AdminApi, null, null);
}

public abstract record AdministrativeCommand(string ReasonCode, string? Reason);

public enum AdministrativeAction
{
    HideListing, RestoreListing,
    ApproveOffice, RejectOffice, SuspendOffice, ReactivateOffice,
    SuspendProvider, ReactivateProvider, RevokeProvider,
}

/// <summary>A decision that only needs a resource, the version the person saw, and a reason.</summary>
public sealed record ResourceCommand(
    AdministrativeAction Action, AdministrativeResourceType ResourceType, Guid ResourceId, uint? ExpectedVersion,
    string ReasonCode, string? Reason, Guid? CaseId = null, Guid? ReportId = null) : AdministrativeCommand(ReasonCode, Reason);

public enum CaseOutcome { NoViolation = 1, RequestCorrection = 2 }

public sealed record StartCaseCommand(Guid CaseId, uint? ExpectedVersion) : AdministrativeCommand("REVIEW_STARTED", null);

public sealed record DecideCaseCommand(Guid CaseId, uint? ExpectedVersion, CaseOutcome Outcome, string ReasonCode, string Reason)
    : AdministrativeCommand(ReasonCode, Reason);

public enum ReportDecision { StartReview = 1, RequestInfo = 2, Close = 3, Reopen = 4, MarkActionRequired = 5 }

/// <summary>MarkActionRequired is a step inside a review; it is recorded like the others.</summary>
public sealed record ReportCommand(
    Guid ReportId, uint? ExpectedVersion, ReportDecision Decision, ListingReportOutcome? Outcome, string ReasonCode, string? Reason)
    : AdministrativeCommand(ReasonCode, Reason);

public enum ApplicationDecision { Approve = 1, Reject = 2, RequestInfo = 3 }

public sealed record ApplicationCommand(
    Guid ApplicationId, uint? ExpectedVersion, ApplicationDecision Decision,
    IReadOnlyList<ServiceCategory> Categories, IReadOnlyList<int> ServiceAreaGovernorateIds,
    string ReasonCode, string? Reason) : AdministrativeCommand(ReasonCode, Reason);

public sealed record ReviewVisibilityCommand(Guid ReviewId, bool Hidden, string ReasonCode, string Reason)
    : AdministrativeCommand(ReasonCode, Reason);

public sealed record ReferCommand(AdministrativeResourceType ResourceType, Guid ResourceId, string ReasonCode, string Reason)
    : AdministrativeCommand(ReasonCode, Reason);

public sealed record ResolveReferralCommand(Guid ReferralId, uint? ExpectedVersion, string ReasonCode, string Reason)
    : AdministrativeCommand(ReasonCode, Reason);

public enum ClassificationEvidence { OwnerDocument = 1, MapLocation = 2, OwnerContact = 3, CatalogPlace = 4 }

/// <summary>Central only. OnlyIfUnset separates giving a first governorate from moving to another one.</summary>
public sealed record JurisdictionCommand(
    AdministrativeResourceType ResourceType, Guid ResourceId, uint? ExpectedVersion, int GovernorateId, bool OnlyIfUnset,
    ClassificationEvidence Evidence, string ReasonCode, string Reason) : AdministrativeCommand(ReasonCode, Reason);

public sealed record ReverseDecisionCommand(Guid DecisionId, string ReasonCode, string Reason) : AdministrativeCommand(ReasonCode, Reason);

public sealed record DecisionResultDto(
    Guid DecisionId, string ReferenceNumber, string Action, DateTime OccurredAt, uint NewVersion, bool Replayed);

/// <summary>
/// The only way an administrative decision takes effect. One command is one transaction: replay check, resource lock,
/// assignment re-check, scoped load, conflict of interest, version, effect, decision row, commit. Central endpoints that
/// existed before use it too, so a rule cannot hold on one surface and be missing on another.
/// </summary>
public interface IAdministrativeDecisionEngine
{
    Task<DecisionResultDto> ExecuteAsync(AdministrativeCommand command, AdminScope scope, DecisionContext context, CancellationToken ct = default);

    /// <summary>
    /// For the central handlers that keep their own transaction; call it before that begins. Refuses with 403 when the
    /// administrator has a relation to the resource and stores the referral, so that another one decides.
    /// </summary>
    Task EnsureNoConflictAsync(AdministrativeResourceType type, Guid resourceId, string action, Guid centralActorId, CancellationToken ct);

    /// <summary>
    /// The same rule for what has no resource type of its own (payments, investments, requests).
    /// <paramref name="ownRightAllowed"/> is for endpoints that the owner uses as well: there somebody who is the owner acts
    /// as one, and only the use of the administrator's right on a related person's resource is refused.
    /// </summary>
    Task EnsureNoConflictAsync(CentralSubject subject, Guid id, string action, Guid centralActorId, bool ownRightAllowed, CancellationToken ct);
}

/// <summary>What the id of an older administration endpoint names. Used only for the conflict of interest rule.</summary>
public enum CentralSubject
{
    Property,
    Agency,
    ListingReport,
    ProviderApplication,
    User,
    PaymentOrder,
    PaymentRefund,
    PlanRequest,
    ListingFee,
    ExtraListingRequest,
    InvestmentProject,
    ServiceRequest,
    PropertyReview,
    PublicLead,
    Referral,
}

/// <summary>What one decision row records. States are plain objects with ids, codes and flags; never contact data or free text.</summary>
public sealed record DecisionEntry(
    string Action, AdministrativeResourceType ResourceType, Guid ResourceId, int? ResourceGovernorateId,
    object PreviousState, object NewState, string ReasonCode, string? Reason,
    Guid? CaseId = null, Guid? OverridesDecisionId = null);

/// <summary>
/// Adds a decision row to the caller's unit of work and never saves, so the row and its effect commit or fail together.
/// For central handlers that keep their own transaction; everything else goes through the engine.
/// </summary>
public interface IAdministrativeDecisionRecorder
{
    void Add(DecisionEntry entry, Guid centralActorId);
}

/// <summary>
/// Restrictions tracked inside the caller's unit of work; never saves. A listing's own take-down columns are kept as the
/// visible shadow of its active restrictions, so older code and every public query keep working unchanged.
/// </summary>
public interface IAdministrativeRestrictionService
{
    Task<IReadOnlyList<AdministrativeRestriction>> GetActiveAsync(AdministrativeTarget target, CancellationToken ct = default);

    /// <summary>The owner hid the listing while it was restricted: lifting the restriction must not publish it.</summary>
    Task OwnerHidAsync(AdministrativeTarget target, CancellationToken ct = default);
}

/// <summary>What an office may do while it waits, was rejected, or is suspended.</summary>
public interface IAgencyStandingPolicy
{
    /// <summary>409 when the office is rejected or suspended. Listings already public are not touched.</summary>
    Task EnsureMayPublishAsync(Guid? agencyId, CancellationToken ct = default);

    /// <summary>409 while suspended: only administration can end a suspension, and ownership cannot move meanwhile.</summary>
    Task EnsureNotSuspendedAsync(Guid agencyId, CancellationToken ct = default);

    /// <summary>Approved and not suspended.</summary>
    Task<bool> IsPubliclyVisibleAsync(Guid agencyId, CancellationToken ct = default);
}

public interface IModerationCaseService
{
    /// <summary>
    /// Call it after the caller's own commit. Scores the resource and opens or raises its case in a unit of work of its
    /// own. Does nothing while RiskCasesEnabled is off, never hides anything and never throws: a missing hint must not
    /// fail a report or a publication.
    /// </summary>
    Task EvaluateAsync(AdministrativeTarget target, string trigger, CancellationToken ct = default);
}
