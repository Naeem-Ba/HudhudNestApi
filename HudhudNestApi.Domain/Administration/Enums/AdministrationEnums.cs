namespace HudhudNestApi.Domain.Administration.Enums;

/// <summary>
/// Life of one assignment. "Expired" is not stored: an Active assignment whose ExpiresAt has passed is refused by the
/// scope resolver at once, and frees its governorate only when central administration revokes or replaces it.
/// </summary>
public enum AdministrativeAssignmentStatus
{
    /// <summary>Created and holding the role, but granting nothing until central administration activates it.</summary>
    Pending = 1,
    Active = 2,
    Suspended = 3,
    Revoked = 4,
    Replaced = 5,
}

/// <summary>What a decision, a restriction, a referral or a jurisdiction change is about. Stored by name.</summary>
public enum AdministrativeResourceType
{
    Property = 1,
    ShortStay = 2,
    Agency = 3,
    ServiceProvider = 4,
    ProviderApplication = 5,
    ListingReport = 6,
    ServiceReview = 7,
    ModerationCase = 8,
    Assignment = 9,
    Referral = 10,
    AccessRequest = 11,
}

/// <summary>Who imposed a restriction. A lower authority can never lift a higher one's restriction.</summary>
public enum RestrictionAuthority
{
    /// <summary>The provincial administrator of the resource's governorate.</summary>
    Provincial = 1,
    Central = 2,

    /// <summary>An automatic rule: the office's plan ended, the office is suspended, or the owner's account was disabled.</summary>
    System = 3,
}

public enum RestrictionKind
{
    /// <summary>A listing is off the site.</summary>
    Hidden = 1,

    /// <summary>An office or a provider is suspended.</summary>
    Suspended = 2,
}

public enum DecisionSource
{
    ProvincialApi = 1,
    AdminApi = 2,
    System = 3,
}

public enum ModerationCaseStatus
{
    Open = 1,
    InReview = 2,
    Referred = 3,
    Decided = 4,

    /// <summary>Closed without a decision, e.g. the listing moved to another governorate before review started.</summary>
    Cancelled = 5,
}

public enum ModerationRiskTier
{
    Low = 1,
    Medium = 2,
    High = 3,
    Critical = 4,
}

public enum ConflictReferralOrigin
{
    /// <summary>The server found a relation while the administrator tried to decide.</summary>
    Detected = 1,

    /// <summary>The administrator declared an interest the platform cannot see.</summary>
    Declared = 2,
}

public enum ConflictReferralStatus
{
    Open = 1,
    Resolved = 2,
}

/// <summary>Why an administrator needs a new second factor. Both kinds need two central administrators.</summary>
public enum AccessRequestKind
{
    FirstActivation = 1,
    MfaRecovery = 2,
}

public enum AccessRequestStatus
{
    AwaitingSecondApproval = 1,

    /// <summary>Two people approved and a one-time enrolment permit exists.</summary>
    Approved = 2,
    Completed = 3,
    Cancelled = 4,
}

/// <summary>
/// How an approver identified the person, by something that exists independently of the account. A video call with an
/// identity document is not in the list on purpose: it may support one of these, it never replaces it.
/// </summary>
public enum IdentityVerificationMethod
{
    InPerson = 1,

    /// <summary>A call the approver placed to a number that was on file before the request.</summary>
    CallbackToKnownNumber = 2,

    /// <summary>Written confirmation from an employer or partner the administration already knew.</summary>
    KnownThirdParty = 3,
}

/// <summary>Where the request came from. Never the account itself: whoever holds a stolen session could ask there.</summary>
public enum AccessRequestChannel
{
    InPerson = 1,
    SupportTicket = 2,
    PhoneCall = 3,
    OfficialLetter = 4,
}

public enum JurisdictionChangeActor
{
    Owner = 1,
    Central = 2,
    System = 3,
}
