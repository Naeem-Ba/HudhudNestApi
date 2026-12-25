using HudhudNestApi.Domain.Administration.Enums;

namespace HudhudNestApi.Domain.Administration.Entities;

/// <summary>
/// One change of the governorate stored on a resource. Append-only. An owner's edit is a DECLARED governorate and is
/// marked as such; only a central decision (<see cref="DecisionId"/>) means that a person verified it.
/// </summary>
public sealed class JurisdictionChange
{
    private JurisdictionChange() { }

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid? PropertyId { get; private set; }
    public Guid? ShortStayListingId { get; private set; }
    public Guid? AgencyId { get; private set; }
    public Guid? ServiceProviderId { get; private set; }
    public int? FromGovernorateId { get; private set; }
    public int? ToGovernorateId { get; private set; }
    public Guid? ChangedByUserId { get; private set; }
    public JurisdictionChangeActor ActorKind { get; private set; }
    public string ReasonCode { get; private set; } = string.Empty;
    public Guid? DecisionId { get; private set; }
    public DateTime OccurredAt { get; private set; }

    public static JurisdictionChange Record(
        AdministrativeTarget target, int? from, int? to, Guid? changedByUserId, JurisdictionChangeActor actorKind,
        string reasonCode, Guid? decisionId, DateTime utcNow)
    {
        target.EnsureSupported();
        return new JurisdictionChange
        {
            PropertyId = target.PropertyId,
            ShortStayListingId = target.ShortStayListingId,
            AgencyId = target.AgencyId,
            ServiceProviderId = target.ServiceProviderId,
            FromGovernorateId = from,
            ToGovernorateId = to,
            ChangedByUserId = changedByUserId,
            ActorKind = actorKind,
            ReasonCode = reasonCode,
            DecisionId = decisionId,
            OccurredAt = utcNow,
        };
    }
}
