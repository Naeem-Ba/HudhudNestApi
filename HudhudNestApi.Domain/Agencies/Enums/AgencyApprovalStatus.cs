namespace HudhudNestApi.Domain.Agencies.Enums;

/// <summary>
/// Whether administration accepted the office. Separate from the owner's own on/off switch (Agency.IsActive), from the
/// verification badge, and from an administrative suspension (an AdministrativeRestriction).
/// </summary>
public enum AgencyApprovalStatus
{
    /// <summary>Works and may publish, but is not in the public directory yet.</summary>
    Pending = 1,

    /// <summary>Also the value of every office that existed before approvals; those have no ApprovalDecidedAt.</summary>
    Approved = 2,
    Rejected = 3,
}
