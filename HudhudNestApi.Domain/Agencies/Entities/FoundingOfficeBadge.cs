using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.Agencies.Entities;

/// <summary>
/// The CURRENT state of an office's Founding Office badge. At most one row per office (unique index on
/// <see cref="AgencyId"/>), so "one active state per office" holds by construction. The full story (every grant and
/// withdrawal) lives in <see cref="FoundingOfficeEvent"/>; this row is only the latest state, kept apart from
/// <see cref="Agency"/> so the office entity does not grow badge fields.
///
/// Only an administrator changes it, through <see cref="Grant"/>, <see cref="Regrant"/> and <see cref="Revoke"/>, each
/// of which returns the history row to store in the same unit of work. Nothing automatic (registration, a rename, a
/// language change, a move to another governorate) calls them.
/// </summary>
public sealed class FoundingOfficeBadge : BaseEntity
{
    private FoundingOfficeBadge() { }

    public Guid AgencyId { get; private set; }

    public FoundingOfficeBadgeStatus Status { get; private set; }

    /// <summary>When the office first received the badge. Never changes.</summary>
    public DateTime FirstGrantedAt { get; private set; }

    /// <summary>When the current (or last) grant happened.</summary>
    public DateTime GrantedAt { get; private set; }

    public Guid GrantedByUserId { get; private set; }

    /// <summary>The office's governorate at the current grant. Null if it had none; the badge does not follow a later move.</summary>
    public int? GrantedGovernorateId { get; private set; }

    public int GrantCount { get; private set; }

    public DateTime? RevokedAt { get; private set; }

    public Guid? RevokedByUserId { get; private set; }

    /// <summary>Administrator-only. Cleared by a later grant (the history row keeps it).</summary>
    public string? RevocationReason { get; private set; }

    public bool IsActive => Status == FoundingOfficeBadgeStatus.Active;

    /// <summary>The office's first grant.</summary>
    public static (FoundingOfficeBadge Badge, FoundingOfficeEvent History) Grant(
        Agency agency, Guid adminUserId, DateTime utcNow)
    {
        var history = FoundingOfficeEvent.Record(
            FoundingOfficeEventType.Granted, agency.Id, agency.Name, adminUserId,
            agency.GovernorateId, agency.DistrictId, null, utcNow);

        var badge = new FoundingOfficeBadge
        {
            AgencyId = agency.Id,
            Status = FoundingOfficeBadgeStatus.Active,
            FirstGrantedAt = utcNow,
            GrantedAt = utcNow,
            GrantedByUserId = adminUserId,
            GrantedGovernorateId = agency.GovernorateId,
            GrantCount = 1,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
        return (badge, history);
    }

    /// <summary>Grants the badge again after a withdrawal. Refused while the office still holds it.</summary>
    public FoundingOfficeEvent Regrant(Agency agency, Guid adminUserId, DateTime utcNow)
    {
        if (IsActive)
            throw new DomainException("المكتب يحمل الشارة أصلًا.");

        var history = FoundingOfficeEvent.Record(
            FoundingOfficeEventType.Granted, agency.Id, agency.Name, adminUserId,
            agency.GovernorateId, agency.DistrictId, null, utcNow);

        Status = FoundingOfficeBadgeStatus.Active;
        GrantedAt = utcNow;
        GrantedByUserId = adminUserId;
        GrantedGovernorateId = agency.GovernorateId;
        GrantCount++;
        RevokedAt = null;
        RevokedByUserId = null;
        RevocationReason = null;
        UpdatedAt = utcNow;
        return history;
    }

    /// <summary>Withdraws the badge with a mandatory reason. Refused when the office does not hold it.</summary>
    public FoundingOfficeEvent Revoke(Agency agency, Guid adminUserId, string reason, DateTime utcNow)
    {
        if (!IsActive)
            throw new DomainException("المكتب لا يحمل الشارة.");

        // Built first: validates the reason before anything on the badge changes.
        var history = FoundingOfficeEvent.Record(
            FoundingOfficeEventType.Revoked, agency.Id, agency.Name, adminUserId,
            agency.GovernorateId, agency.DistrictId, reason, utcNow);

        Status = FoundingOfficeBadgeStatus.Revoked;
        RevokedAt = utcNow;
        RevokedByUserId = adminUserId;
        RevocationReason = history.Reason;
        UpdatedAt = utcNow;
        return history;
    }
}
