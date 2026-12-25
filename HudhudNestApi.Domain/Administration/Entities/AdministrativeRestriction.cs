using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.Administration.Entities;

/// <summary>Exactly one of the four targets a restriction, a case or a jurisdiction change can point at.</summary>
public readonly record struct AdministrativeTarget(AdministrativeResourceType Type, Guid Id)
{
    public Guid? PropertyId => Type == AdministrativeResourceType.Property ? Id : null;
    public Guid? ShortStayListingId => Type == AdministrativeResourceType.ShortStay ? Id : null;
    public Guid? AgencyId => Type == AdministrativeResourceType.Agency ? Id : null;
    public Guid? ServiceProviderId => Type == AdministrativeResourceType.ServiceProvider ? Id : null;

    public void EnsureSupported()
    {
        if (Id == Guid.Empty || Type is not (AdministrativeResourceType.Property or AdministrativeResourceType.ShortStay
            or AdministrativeResourceType.Agency or AdministrativeResourceType.ServiceProvider))
            throw new DomainException($"{Type} cannot be the target.");
    }
}

/// <summary>
/// One reason why a resource is held back right now. Several can be active together, one per authority, and the resource
/// comes back only when the last one is lifted, and only if it was visible before the first one. That is what keeps a
/// provincial restore, a renewed plan or a re-enabled account from republishing something another authority hid.
/// </summary>
public sealed class AdministrativeRestriction
{
    private AdministrativeRestriction() { }

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid? PropertyId { get; private set; }
    public Guid? ShortStayListingId { get; private set; }
    public Guid? AgencyId { get; private set; }
    public Guid? ServiceProviderId { get; private set; }
    public RestrictionKind Kind { get; private set; }
    public RestrictionAuthority Authority { get; private set; }
    public string ReasonCode { get; private set; } = string.Empty;
    public Guid? ImposedByDecisionId { get; private set; }

    /// <summary>
    /// Whether the listing was public before the FIRST active restriction. Null for take-downs copied from before this
    /// table existed: that fact was never stored. An owner who hides the listing meanwhile sets it to false.
    /// </summary>
    public bool? WasPublishedBefore { get; private set; }

    /// <summary>Copied from an older take-down that has no decision row. No decision is invented for it.</summary>
    public bool IsLegacy { get; private set; }
    public DateTime ImposedAt { get; private set; }
    public DateTime? LiftedAt { get; private set; }
    public Guid? LiftedByDecisionId { get; private set; }

    public bool IsActive => LiftedAt is null;

    public static AdministrativeRestriction Impose(
        AdministrativeTarget target, RestrictionKind kind, RestrictionAuthority authority, string reasonCode,
        Guid? decisionId, bool? wasPublishedBefore, DateTime utcNow, bool isLegacy = false)
    {
        target.EnsureSupported();
        if (authority != RestrictionAuthority.System && decisionId is null && !isLegacy)
            throw new DomainException("A restriction imposed by a person needs its decision.");

        return new AdministrativeRestriction
        {
            PropertyId = target.PropertyId,
            ShortStayListingId = target.ShortStayListingId,
            AgencyId = target.AgencyId,
            ServiceProviderId = target.ServiceProviderId,
            Kind = kind,
            Authority = authority,
            ReasonCode = reasonCode,
            ImposedByDecisionId = decisionId,
            WasPublishedBefore = wasPublishedBefore,
            IsLegacy = isLegacy,
            ImposedAt = utcNow,
        };
    }

    public void Lift(Guid? decisionId, DateTime utcNow)
    {
        if (!IsActive) return;
        LiftedAt = utcNow;
        LiftedByDecisionId = decisionId;
    }

    public void OwnerHidMeanwhile() => WasPublishedBefore = false;
}
