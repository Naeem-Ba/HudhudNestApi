namespace HudhudNestApi.Domain.Agencies.Enums;

/// <summary>Where an office stands with the Founding Office badge. Stored as a string.</summary>
public enum FoundingOfficeBadgeStatus
{
    /// <summary>The office holds the badge now.</summary>
    Active = 1,

    /// <summary>An administrator withdrew it. The office keeps its history and may be granted it again by an administrator.</summary>
    Revoked = 2,
}

/// <summary>What happened in one history row. Stored as a string.</summary>
public enum FoundingOfficeEventType
{
    Granted = 1,
    Revoked = 2,
}
