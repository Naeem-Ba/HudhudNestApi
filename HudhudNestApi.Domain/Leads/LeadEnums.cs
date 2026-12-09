namespace HudhudNestApi.Domain.Leads;

/// <summary>What the visitor wants. Short-stay is deliberately not a lead kind: it keeps its own booking flow.</summary>
public enum LeadKind
{
    Buy = 1,
    Rent = 2,
}

public enum LeadPreferredContact
{
    Phone = 1,
    WhatsApp = 2,
}

public enum LeadContactTime
{
    Anytime = 0,
    Morning = 1,
    Afternoon = 2,
    Evening = 3,
}

/// <summary>State of the single main lead, independent of what each office does with it.</summary>
public enum LeadStatus
{
    /// <summary>Saved; distribution has not run yet (only seen if distribution failed and awaits a retry).</summary>
    Received = 1,

    /// <summary>At least one office was assigned.</summary>
    Distributed = 2,

    /// <summary>Distribution ran and found no eligible office. An administrator can redistribute.</summary>
    NoEligibleOffice = 3,
}

/// <summary>Where one office stands with a lead. New is only the starting state: an office cannot move back to it.</summary>
public enum LeadAssignmentStatus
{
    New = 1,
    Viewed = 2,
    Contacted = 3,
    InProgress = 4,
    Completed = 5,
    ClosedNoResult = 6,

    /// <summary>The whole request was closed (by the customer, by the grace period or by an administrator) while this office still had it open.</summary>
    LeadClosed = 7,
}

/// <summary>How the contact attempt went. Recorded with a note; None means a plain note.</summary>
public enum LeadContactOutcome
{
    None = 0,
    Reached = 1,
    NoAnswer = 2,
    CallBackLater = 3,
    NotInterested = 4,
    WrongNumber = 5,
    ViewingArranged = 6,
}

/// <summary>Why the office is on the lead, strongest first. Stored so an administrator can review the rule that applied.</summary>
public enum LeadMatchLevel
{
    /// <summary>The lead was sent from this office's own listing.</summary>
    ListingOffice = 1,
    Neighborhood = 2,
    District = 3,
    Governorate = 4,
    NeighboringGovernorate = 5,

    /// <summary>Added by an administrator.</summary>
    Manual = 9,
}

/// <summary>What the customer tells us about their request. Only the first two close it.</summary>
public enum LeadCustomerOutcome
{
    /// <summary>"I agreed with an office." Closes the request; counts as a confirmed success only when an office had also reported completion.</summary>
    AgreedWithOffice = 1,

    /// <summary>"I no longer need it." Closes the request.</summary>
    NoLongerNeeded = 2,

    /// <summary>"I am still searching." Never closes; cancels an automatic close that was waiting for the customer.</summary>
    StillSearching = 3,

    /// <summary>"The contact I got was not suitable." Never closes; an administrator is told (a note for administrators only).</summary>
    NotSatisfiedWithContact = 4,
}

/// <summary>Why a request was closed.</summary>
public enum LeadClosedReason
{
    Customer = 1,

    /// <summary>An office reported completion, the customer did not answer within the grace period: closed as "completed, unconfirmed". Never counted as a confirmed success.</summary>
    GraceExpired = 2,

    Admin = 3,
}

/// <summary>
/// The plain-language state of a request, derived (never stored) from the request and what its offices reported. Offices cannot
/// set it, so it is the same for the customer, the offices and the administrator.
/// </summary>
public enum LeadLifecycleState
{
    NotViewed = 1,
    ViewedNoContact = 2,
    OfficeReportedContact = 3,
    CustomerConfirmedContact = 4,

    /// <summary>An office reported completion; the customer has not answered yet and the grace period is running.</summary>
    CompletedByOffice = 5,

    /// <summary>An office reported completion and the customer confirmed it.</summary>
    CompletedConfirmedByCustomer = 6,

    /// <summary>The customer closed the request (agreed without an office report, or no longer needs it).</summary>
    ClosedByCustomer = 7,

    /// <summary>Closed after the grace period on the office's word alone. Never a confirmed success.</summary>
    CompletedUnconfirmed = 8,

    ClosedByAdmin = 9,
}

public enum LeadLifecycleEventType
{
    CompletionReported = 1,
    CompletionWithdrawn = 2,
    CustomerClosed = 3,
    CustomerDisputedCompletion = 4,
    CustomerFeedback = 5,
    GraceExpiredClosed = 6,
    AdminClosed = 7,
    AdminReopened = 8,

    /// <summary>A customer notice (reason = its kind) was delivered, or there was no channel to deliver it on. Never repeated.</summary>
    CustomerNoticeSent = 9,

    /// <summary>A customer notice failed (reason = its kind). The repair pass tries again a few times.</summary>
    CustomerNoticeFailed = 10,
}

/// <summary>Who caused a lifecycle event. Stored so the history cannot be mistaken for something an office wrote.</summary>
public enum LeadEventSource
{
    Customer = 1,
    Office = 2,
    Admin = 3,
    System = 4,
}

/// <summary>What the last automatic escalation round did for a lead that no office had looked at.</summary>
public enum LeadEscalationOutcome
{
    /// <summary>Qualified offices were added (and will be notified like the first ones).</summary>
    AddedOffices = 1,

    /// <summary>The same rules found no further eligible office. The lead stays open and the administrator sees why.</summary>
    NoOfficeAvailable = 2,

    /// <summary>The lead already reached the most offices allowed in total, so none were added.</summary>
    LimitReached = 3,
}

/// <summary>Who in an office is told about a new lead. The owner chooses; the default is everyone who can open the inbox.</summary>
public enum LeadNotifyMode
{
    /// <summary>Only the office owner (the behaviour before 2026-12-09).</summary>
    OwnerOnly = 1,

    /// <summary>The owner and every other member who can open the lead inbox (active, not banned, not locked).</summary>
    AllAuthorizedMembers = 2,
}
