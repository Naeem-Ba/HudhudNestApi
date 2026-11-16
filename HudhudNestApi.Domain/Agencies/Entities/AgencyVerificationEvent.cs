using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.Agencies.Entities;

/// <summary>
/// Append-only history of an office's verification status: who changed it, from what, to what, when and
/// why. Written in the same transaction as the change on <see cref="Agency"/>, never edited afterwards.
/// </summary>
public sealed class AgencyVerificationEvent : BaseEntity
{
    public const int ReasonMaxLength = 1000;

    private AgencyVerificationEvent() { }

    public Guid AgencyId { get; private set; }

    public AgencyVerificationStatus FromStatus { get; private set; }

    public AgencyVerificationStatus ToStatus { get; private set; }

    /// <summary>The administrator who made the change.</summary>
    public Guid ActorUserId { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public static AgencyVerificationEvent Record(
        Guid agencyId,
        AgencyVerificationStatus fromStatus,
        AgencyVerificationStatus toStatus,
        Guid actorUserId,
        string reason,
        DateTime utcNow)
    {
        if (agencyId == Guid.Empty)
            throw new DomainException("معرّف المكتب مطلوب.");

        if (actorUserId == Guid.Empty)
            throw new DomainException("معرّف المسؤول عن التوثيق مطلوب.");

        if (string.IsNullOrWhiteSpace(reason))
            throw new DomainException("سبب تغيير حالة التوثيق مطلوب.");

        var trimmed = reason.Trim();
        if (trimmed.Length > ReasonMaxLength)
            throw new DomainException($"سبب تغيير حالة التوثيق يجب ألا يتجاوز {ReasonMaxLength} حرفًا.");

        return new AgencyVerificationEvent
        {
            AgencyId = agencyId,
            FromStatus = fromStatus,
            ToStatus = toStatus,
            ActorUserId = actorUserId,
            Reason = trimmed,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
    }
}
