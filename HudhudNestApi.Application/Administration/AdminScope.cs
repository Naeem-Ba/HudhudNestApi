namespace HudhudNestApi.Application.Administration;

/// <summary>
/// Whose resources the caller may touch. Built only by <see cref="IAdminScopeResolver"/> from the database, never from a
/// token claim or a request value. Every provincial query and command takes one, so forgetting it does not compile.
/// </summary>
public abstract record AdminScope(Guid ActorId)
{
    /// <summary>Every governorate, and resources that have none.</summary>
    public sealed record Central(Guid ActorId) : AdminScope(ActorId);

    /// <summary>One governorate. A resource without a governorate never matches.</summary>
    public sealed record Governorate(Guid ActorId, Guid AssignmentId, int GovernorateId) : AdminScope(ActorId);
}

public enum MfaRequirement
{
    /// <summary>The access token was issued after a verified second factor.</summary>
    Session = 1,

    /// <summary>The second factor was verified within <see cref="AdminPermissions.MfaFreshness"/>.</summary>
    Fresh = 2,
}

public sealed record AdminPermission(string Name, bool Provincial, MfaRequirement Mfa);

/// <summary>
/// The whole permission catalogue. It is code, not a table: with two roles a table would only add a second way to
/// escalate. A provincial administrator holds exactly the permissions marked Provincial, and only while assigned.
/// </summary>
public static class AdminPermissions
{
    public static readonly TimeSpan MfaFreshness = TimeSpan.FromMinutes(10);

    public const string OfficesView = "offices.view";
    public const string OfficesApprove = "offices.approve";
    public const string OfficesReject = "offices.reject";
    public const string OfficesSuspend = "offices.suspend";
    public const string OfficesReactivate = "offices.reactivate";
    public const string ListingsView = "listings.view";
    public const string ListingsReview = "listings.review";
    public const string ListingsHide = "listings.hide";
    public const string ListingsRestore = "listings.restore";
    public const string ReportsView = "reports.view";
    public const string ReportsDecide = "reports.decide";
    public const string ProvidersView = "providers.view";
    public const string ProvidersDecide = "providers.decide";
    public const string ProvidersSuspend = "providers.suspend";
    public const string ServicesReview = "services.review";
    public const string CasesRefer = "cases.refer";
    public const string DecisionsView = "decisions.view";
    public const string JurisdictionChange = "jurisdiction.change";
    public const string AssignmentsManage = "assignments.manage";
    public const string AssignmentsView = "assignments.view";
    public const string DecisionsReverse = "decisions.reverse";
    public const string ProvidersRevoke = "providers.revoke";
    public const string ReferralsResolve = "referrals.resolve";

    public static readonly IReadOnlyDictionary<string, AdminPermission> All = new AdminPermission[]
    {
        new(OfficesView, true, MfaRequirement.Session),
        new(OfficesApprove, true, MfaRequirement.Session),
        new(OfficesReject, true, MfaRequirement.Session),
        new(OfficesSuspend, true, MfaRequirement.Fresh),
        new(OfficesReactivate, true, MfaRequirement.Fresh),
        new(ListingsView, true, MfaRequirement.Session),
        new(ListingsReview, true, MfaRequirement.Session),
        new(ListingsHide, true, MfaRequirement.Fresh),
        new(ListingsRestore, true, MfaRequirement.Session),
        new(ReportsView, true, MfaRequirement.Session),
        new(ReportsDecide, true, MfaRequirement.Session),
        new(ProvidersView, true, MfaRequirement.Session),
        new(ProvidersDecide, true, MfaRequirement.Session),
        new(ProvidersSuspend, true, MfaRequirement.Fresh),
        new(ServicesReview, true, MfaRequirement.Session),
        new(CasesRefer, true, MfaRequirement.Session),
        new(DecisionsView, true, MfaRequirement.Session),
        new(JurisdictionChange, false, MfaRequirement.Fresh),
        new(AssignmentsView, false, MfaRequirement.Session),
        new(AssignmentsManage, false, MfaRequirement.Fresh),
        new(DecisionsReverse, false, MfaRequirement.Fresh),
        new(ProvidersRevoke, false, MfaRequirement.Fresh),
        new(ReferralsResolve, false, MfaRequirement.Fresh),
    }.ToDictionary(p => p.Name, StringComparer.Ordinal);

    public static readonly IReadOnlyList<string> ForProvinceAdmin =
        [.. All.Values.Where(p => p.Provincial).Select(p => p.Name)];
}

/// <summary>Stable codes of the regional surfaces. The client translates codes, never messages.</summary>
public static class AdministrationErrorCodes
{
    public const string NotFound = "RESOURCE_NOT_FOUND";
    public const string AssignmentRequired = "ASSIGNMENT_REQUIRED";
    public const string AssignmentInactive = "ASSIGNMENT_INACTIVE";
    public const string AssignmentSuspended = "ASSIGNMENT_SUSPENDED";
    public const string PermissionMissing = "PERMISSION_MISSING";
    public const string MfaRequired = "ADMIN_MFA_REQUIRED";
    public const string MfaStale = "ADMIN_MFA_STALE";
    public const string ConflictOfInterest = "CONFLICT_OF_INTEREST";
    public const string ScopeParameter = "SCOPE_PARAMETER_NOT_ALLOWED";
    public const string Concurrency = "CONCURRENCY_CONFLICT";
    public const string CentralDecision = "DECISION_BY_CENTRAL_ADMIN";
    public const string NotRestricted = "NOT_RESTRICTED";
    public const string AlreadyRestricted = "ALREADY_RESTRICTED";
    public const string IdempotencyKeyRequired = "IDEMPOTENCY_KEY_REQUIRED";
    public const string IdempotencyKeyReused = "IDEMPOTENCY_KEY_REUSED";
    public const string GovernorateAssigned = "GOVERNORATE_ALREADY_ASSIGNED";
    public const string UserAssigned = "USER_ALREADY_ASSIGNED";
    public const string AssignmentChanged = "ASSIGNMENT_CHANGED";
    public const string AssignmentState = "ASSIGNMENT_STATE";
    public const string AssignmentMfaNotReady = "ASSIGNMENT_MFA_NOT_READY";
    public const string AccessRequestOpen = "ACCESS_REQUEST_OPEN";
    public const string AccessRequestState = "ACCESS_REQUEST_STATE";
    public const string SecondApproverRequired = "SECOND_APPROVER_REQUIRED";
    public const string ApproverTooNew = "APPROVER_TOO_NEW";
    public const string AdminRoleAwaitsApproval = "ADMIN_ROLE_AWAITS_SECOND_APPROVAL";
    public const string EnrolmentPermitInvalid = "ENROLMENT_PERMIT_INVALID";
    public const string AdministratorOwnsLocalOffice = "ADMINISTRATOR_OWNS_LOCAL_OFFICE";
    public const string AssigneeNotEligible = "ASSIGNEE_NOT_ELIGIBLE";
    public const string InterestsNotAcknowledged = "INTERESTS_NOT_ACKNOWLEDGED";
    public const string RegionalDisabled = "REGIONAL_ADMINISTRATION_DISABLED";
    public const string UseRegionalAssignment = "USE_REGIONAL_ASSIGNMENT";
    public const string UserHasOpenAssignment = "USER_HAS_OPEN_ASSIGNMENT";
    public const string LocationLocked = "RESOURCE_LOCATION_LOCKED";
    public const string AgencySeatLocked = "AGENCY_SEAT_LOCKED";
    public const string AgencySuspended = "AGENCY_ADMIN_SUSPENDED";
    public const string AgencyRejected = "AGENCY_REJECTED";
    public const string AlreadyClassified = "ALREADY_CLASSIFIED";
    public const string NotClassified = "NOT_CLASSIFIED";
    public const string DecisionSuperseded = "DECISION_SUPERSEDED";
    public const string DecisionAlreadyReversed = "DECISION_ALREADY_REVERSED";
    public const string DecisionNotReversible = "DECISION_NOT_REVERSIBLE";
    public const string UnknownGovernorate = "UNKNOWN_GOVERNORATE";
    public const string ResourceState = "RESOURCE_STATE";
    public const string ReferredToCentral = "REFERRED_TO_CENTRAL";
}

/// <summary>Reason codes a person may choose. Codes are kept for good; the free text beside them can be erased.</summary>
public static class DecisionReasonCodes
{
    public static readonly IReadOnlySet<string> Selectable = new HashSet<string>(StringComparer.Ordinal)
    {
        "FAKE_LISTING", "FRAUD_SUSPICION", "SAFETY", "LEGAL", "ILLEGAL_CONTENT", "MISLEADING_INFORMATION", "DUPLICATE",
        "WRONG_LOCATION", "INCOMPLETE_DOCUMENTS", "INVALID_LICENSE", "REPEATED_VIOLATIONS", "ISSUE_RESOLVED",
        "NO_VIOLATION", "CORRECTION_REQUESTED", "REQUIREMENTS_MET", "INFORMATION_NEEDED", "OWNER_REQUEST",
        "PLANNED_HANDOVER", "PERFORMANCE", "RESIGNATION", "INCIDENT", "MISTAKE", "OTHER",
    };

    /// <summary>Reasons for passing something to central administration. The first one blocks the person who declares it.</summary>
    public const string ConflictDeclared = "CONFLICT_DECLARED";
    public static readonly IReadOnlySet<string> Referral = new HashSet<string>(StringComparer.Ordinal)
        { ConflictDeclared, "OFFICE_ACTION", "LEGAL", "SAFETY", "MULTI_PROVINCE", "OTHER" };

    /// <summary>Written when an older client restores something without saying why.</summary>
    public const string NotProvided = "REASON_NOT_PROVIDED";
    public const string AdminAction = "ADMIN_ACTION";
    public const string PlanExpired = "AGENCY_PLAN_EXPIRED";
    public const string AccountDisabled = "ACCOUNT_DISABLED";
    public const string AgencySuspended = "AGENCY_SUSPENDED";
    public const string LegacyTakeDown = "LEGACY_TAKE_DOWN";
}

/// <summary>Everything ships switched off. Switching Enabled off again stops every provincial permission at once.</summary>
public sealed class RegionalAdministrationOptions
{
    public const string SectionName = "RegionalAdministration";

    /// <summary>Off: /api/provincial answers 404 to everyone and no assignment can be activated.</summary>
    public bool Enabled { get; set; }

    /// <summary>Off: a new office is approved on creation, as before. On: it waits, and must name its governorate.</summary>
    public bool OfficeApprovalRequired { get; set; }

    /// <summary>Off: no review case is opened automatically.</summary>
    public bool RiskCasesEnabled { get; set; }

    /// <summary>Off: a provider application without a headquarters is accepted and waits in the central queue.</summary>
    public bool ProviderHeadquartersRequired { get; set; }

    /// <summary>
    /// Off: one central administrator grants the Admin role, as before. On: the first call only records the request, and a
    /// second central administrator who makes the same call within three days grants it. With a single administrator
    /// nobody can then grant it. Works without <see cref="Enabled"/>.
    /// </summary>
    public bool AdminRoleSecondApprovalRequired { get; set; }
}
