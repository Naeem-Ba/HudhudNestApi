namespace HudhudNestApi.Domain.Agencies.Enums;

/// <summary>
/// Where an office stands in the administrative verification process. Only an administrator moves an
/// office between these states (never a payment, a plan or the owner), and every move is recorded in
/// <see cref="Entities.AgencyVerificationEvent"/>. Only <see cref="Verified"/> may show a badge.
/// Stored as a string, so the numbers below are never persisted.
/// </summary>
public enum AgencyVerificationStatus
{
    /// <summary>Default for every office, including every office that existed before verification.</summary>
    Unverified = 0,

    /// <summary>An administrator is checking the office's documents outside the platform.</summary>
    Pending = 1,

    Verified = 2,

    Rejected = 3,

    /// <summary>Was verified, then withdrawn by an administrator.</summary>
    Revoked = 4,
}
