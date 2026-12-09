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
