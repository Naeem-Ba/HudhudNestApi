using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.Administration.Entities;

/// <summary>
/// Who is responsible for one governorate, and when. Rows are never deleted, so the history stays complete.
/// "One active administrator per governorate" and "one open assignment per person" are partial unique indexes in the
/// database; the checks here only give a clearer answer earlier.
/// </summary>
public sealed class AdministrativeAssignment
{
    public const int MaxReasonCodeLength = 40;

    private AdministrativeAssignment() { }

    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid UserId { get; private set; }
    public int GovernorateId { get; private set; }
    public AdministrativeAssignmentStatus Status { get; private set; }
    public DateTime? ActivatedAt { get; private set; }
    public DateTime? ExpiresAt { get; private set; }
    public DateTime? EndedAt { get; private set; }
    public string? EndReasonCode { get; private set; }
    public Guid AssignedByUserId { get; private set; }
    public Guid? ReplacedByAssignmentId { get; private set; }

    /// <summary>
    /// Interests the SERVER found when the assignment was created (codes such as AGENCY_OWNER), comma separated.
    /// Recorded whatever the client sent, so the acknowledgement below can be checked against it later.
    /// </summary>
    public string? DetectedInterests { get; private set; }

    /// <summary>The central administrator confirmed having seen <see cref="DetectedInterests"/>.</summary>
    public bool InterestsAcknowledged { get; private set; }

    public DateTime CreatedAt { get; private set; }
    public DateTime UpdatedAt { get; private set; }

    public static AdministrativeAssignment Create(
        Guid userId, int governorateId, Guid assignedByUserId, DateTime? expiresAt,
        IReadOnlyCollection<string> detectedInterests, bool interestsAcknowledged, DateTime utcNow)
    {
        if (userId == Guid.Empty || governorateId <= 0)
            throw new DomainException("An assignment needs a person and a governorate.");
        if (userId == assignedByUserId)
            throw new DomainException("Nobody can assign themselves.");
        if (expiresAt is { } end && end <= utcNow)
            throw new DomainException("The assignment would already have expired.");

        return new AdministrativeAssignment
        {
            UserId = userId,
            GovernorateId = governorateId,
            AssignedByUserId = assignedByUserId,
            ExpiresAt = expiresAt,
            DetectedInterests = detectedInterests.Count == 0 ? null : string.Join(',', detectedInterests.Order(StringComparer.Ordinal)),
            InterestsAcknowledged = interestsAcknowledged,
            Status = AdministrativeAssignmentStatus.Pending,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
    }

    public bool IsOpen => Status is AdministrativeAssignmentStatus.Pending
        or AdministrativeAssignmentStatus.Active or AdministrativeAssignmentStatus.Suspended;

    public bool IsExpired(DateTime utcNow) => ExpiresAt is { } end && end <= utcNow;

    /// <summary>The only state that grants anything.</summary>
    public bool IsEffective(DateTime utcNow) => Status == AdministrativeAssignmentStatus.Active && !IsExpired(utcNow);

    public void Activate(DateTime utcNow)
    {
        Require(Status is AdministrativeAssignmentStatus.Pending or AdministrativeAssignmentStatus.Suspended);
        if (IsExpired(utcNow))
            throw new InvalidStateTransitionException("The assignment has expired.", "ASSIGNMENT_EXPIRED");
        Status = AdministrativeAssignmentStatus.Active;
        ActivatedAt = utcNow;
        UpdatedAt = utcNow;
    }

    public void Suspend(DateTime utcNow)
    {
        Require(Status == AdministrativeAssignmentStatus.Active);
        Status = AdministrativeAssignmentStatus.Suspended;
        UpdatedAt = utcNow;
    }

    public void Revoke(string reasonCode, DateTime utcNow)
    {
        Require(IsOpen);
        End(AdministrativeAssignmentStatus.Revoked, reasonCode, utcNow);
    }

    public void ReplaceWith(AdministrativeAssignment successor, string reasonCode, DateTime utcNow)
    {
        Require(Status == AdministrativeAssignmentStatus.Active);
        if (successor.Id == Id || successor.GovernorateId != GovernorateId)
            throw new DomainException("A replacement must be another assignment for the same governorate.");
        ReplacedByAssignmentId = successor.Id;
        End(AdministrativeAssignmentStatus.Replaced, reasonCode, utcNow);
    }

    private void End(AdministrativeAssignmentStatus status, string reasonCode, DateTime utcNow)
    {
        Status = status;
        EndReasonCode = reasonCode;
        EndedAt = utcNow;
        UpdatedAt = utcNow;
    }

    private void Require(bool allowed)
    {
        if (!allowed)
            throw new InvalidStateTransitionException($"The assignment is {Status}.", "ASSIGNMENT_STATE");
    }
}
