using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.Agencies.Entities;

/// <summary>
/// Append-only history of the Founding Office badge: every grant and every withdrawal, who did it, to which office,
/// where the office was at that moment and why. Rows are written in the same transaction as the change on
/// <see cref="FoundingOfficeBadge"/> and are never edited afterwards (the application has no update path and the
/// database refuses UPDATE and DELETE on the table).
/// </summary>
public sealed class FoundingOfficeEvent : BaseEntity
{
    public const int ReasonMaxLength = 1000;

    private FoundingOfficeEvent() { }

    public Guid AgencyId { get; private set; }

    public FoundingOfficeEventType Type { get; private set; }

    /// <summary>The administrator who did it.</summary>
    public Guid ActorUserId { get; private set; }

    /// <summary>The office's governorate WHEN this happened. Null when the office had none: it is never guessed.</summary>
    public int? GovernorateIdAtTime { get; private set; }

    public int? DistrictIdAtTime { get; private set; }

    /// <summary>The office's name when this happened, so the history reads correctly after a rename.</summary>
    public string OfficeNameAtTime { get; private set; } = string.Empty;

    /// <summary>Required for a withdrawal; null for a grant. Administrator-only: no public contract carries it.</summary>
    public string? Reason { get; private set; }

    internal static FoundingOfficeEvent Record(
        FoundingOfficeEventType type,
        Guid agencyId,
        string officeName,
        Guid actorUserId,
        int? governorateId,
        int? districtId,
        string? reason,
        DateTime utcNow)
    {
        if (!Enum.IsDefined(type))
            throw new DomainException("نوع العملية غير معروف.");
        if (agencyId == Guid.Empty)
            throw new DomainException("معرّف المكتب مطلوب.");
        if (actorUserId == Guid.Empty)
            throw new DomainException("معرّف المسؤول مطلوب.");

        string? trimmed = null;
        if (type == FoundingOfficeEventType.Revoked)
        {
            if (string.IsNullOrWhiteSpace(reason))
                throw new DomainException("سبب سحب الشارة مطلوب.");
            trimmed = reason.Trim();
            if (trimmed.Length > ReasonMaxLength)
                throw new DomainException($"سبب سحب الشارة يجب ألا يتجاوز {ReasonMaxLength} حرفًا.");
        }

        return new FoundingOfficeEvent
        {
            AgencyId = agencyId,
            Type = type,
            ActorUserId = actorUserId,
            GovernorateIdAtTime = governorateId,
            DistrictIdAtTime = districtId,
            OfficeNameAtTime = officeName,
            Reason = trimmed,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
    }
}
