using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.Administration.Entities;

/// <summary>
/// One administrator is kept away from one resource. The block outlives the referral: resolving it does not give the
/// administrator the decision back, whether or not the relation still exists.
/// </summary>
public sealed class ConflictOfInterestReferral
{
    private ConflictOfInterestReferral() { }

    public Guid Id { get; private set; } = Guid.NewGuid();
    public AdministrativeResourceType ResourceType { get; private set; }
    public Guid ResourceId { get; private set; }

    /// <summary>Null for a central administrator, who has no assignment.</summary>
    public Guid? AssignmentId { get; private set; }

    /// <summary>The administrator, kept beside the assignment so the block follows the person into a new assignment.</summary>
    public Guid UserId { get; private set; }
    public string[] RelationCodes { get; private set; } = [];
    public ConflictReferralOrigin Origin { get; private set; }
    public ConflictReferralStatus Status { get; private set; }

    /// <summary>What the administrator was trying to do; null for a declaration.</summary>
    public string? AttemptedAction { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? ResolvedAt { get; private set; }
    public Guid? ResolvedDecisionId { get; private set; }

    public static ConflictOfInterestReferral Open(
        AdministrativeResourceType resourceType, Guid resourceId, Guid? assignmentId, Guid userId,
        IReadOnlyCollection<string> relationCodes, ConflictReferralOrigin origin, string? attemptedAction, DateTime utcNow)
    {
        if (relationCodes.Count == 0)
            throw new DomainException("A referral needs at least one relation code.");
        return new ConflictOfInterestReferral
        {
            ResourceType = resourceType,
            ResourceId = resourceId,
            AssignmentId = assignmentId,
            UserId = userId,
            RelationCodes = [.. relationCodes.Distinct().Order(StringComparer.Ordinal)],
            Origin = origin,
            Status = ConflictReferralStatus.Open,
            AttemptedAction = attemptedAction,
            CreatedAt = utcNow,
        };
    }

    public void Resolve(Guid decisionId, DateTime utcNow)
    {
        if (Status == ConflictReferralStatus.Resolved)
            throw new InvalidStateTransitionException("The referral is already resolved.", "REFERRAL_ALREADY_RESOLVED");
        Status = ConflictReferralStatus.Resolved;
        ResolvedDecisionId = decisionId;
        ResolvedAt = utcNow;
    }
}
