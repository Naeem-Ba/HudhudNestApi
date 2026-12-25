using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Domain.Administration.Entities;

/// <summary>What one approver did to be sure who the person is. A reference to the paper record, never a document.</summary>
public sealed record IdentityEvidence(IdentityVerificationMethod Method, string Reference);

/// <summary>
/// Two central administrators let a provincial administrator register a new second factor: for the first activation, or
/// after the device was lost. The second approval issues a permit that works once, briefly, and for this account and
/// assignment only. Its code is never stored, only its hash.
/// </summary>
public sealed class AdministrativeAccessRequest
{
    public const int MaxReferenceLength = 120;
    public const int MaxFailedAttempts = 5;
    public static readonly TimeSpan ApprovalWindow = TimeSpan.FromHours(72);
    public static readonly TimeSpan PermitLifetime = TimeSpan.FromMinutes(30);

    private AdministrativeAccessRequest() { }

    public Guid Id { get; private set; } = Guid.NewGuid();
    public AccessRequestKind Kind { get; private set; }
    public AccessRequestStatus Status { get; private set; }
    public Guid AssignmentId { get; private set; }

    /// <summary>The person who gets access. Neither approver may be this person.</summary>
    public Guid UserId { get; private set; }
    public AccessRequestChannel Channel { get; private set; }

    public Guid OpenedByUserId { get; private set; }
    public IdentityVerificationMethod FirstMethod { get; private set; }
    public string FirstReference { get; private set; } = string.Empty;
    public DateTime OpenedAt { get; private set; }

    public Guid? ApprovedByUserId { get; private set; }
    public IdentityVerificationMethod? SecondMethod { get; private set; }
    public string? SecondReference { get; private set; }
    public DateTime? ApprovedAt { get; private set; }

    /// <summary>The active administrator this activation takes over from, agreed by both approvers.</summary>
    public Guid? ReplacesAssignmentId { get; private set; }

    /// <summary>The recovery itself suspended an active assignment, so finishing it brings that assignment back.</summary>
    public bool RestoresAssignment { get; private set; }

    public string? PermitHash { get; private set; }
    public DateTime? PermitExpiresAt { get; private set; }
    public int FailedAttempts { get; private set; }

    public DateTime? EndedAt { get; private set; }
    public string? EndReasonCode { get; private set; }

    public bool IsOpen => Status is AccessRequestStatus.AwaitingSecondApproval or AccessRequestStatus.Approved;

    public bool IsExpired(DateTime utcNow) => Status switch
    {
        AccessRequestStatus.AwaitingSecondApproval => OpenedAt + ApprovalWindow <= utcNow,
        AccessRequestStatus.Approved => PermitExpiresAt <= utcNow,
        _ => false,
    };

    public static AdministrativeAccessRequest Open(
        AccessRequestKind kind, Guid assignmentId, Guid userId, Guid openedByUserId, AccessRequestChannel channel,
        IdentityEvidence evidence, Guid? replacesAssignmentId, bool restoresAssignment, DateTime utcNow)
    {
        if (openedByUserId == userId)
            throw new DomainException("Nobody approves their own access.");
        return new AdministrativeAccessRequest
        {
            Kind = kind,
            Status = AccessRequestStatus.AwaitingSecondApproval,
            AssignmentId = assignmentId,
            UserId = userId,
            Channel = channel,
            OpenedByUserId = openedByUserId,
            FirstMethod = evidence.Method,
            FirstReference = Checked(evidence.Reference),
            OpenedAt = utcNow,
            ReplacesAssignmentId = replacesAssignmentId,
            RestoresAssignment = restoresAssignment,
        };
    }

    public void Approve(Guid approverUserId, IdentityEvidence evidence, string permitHash, DateTime utcNow)
    {
        Require(Status == AccessRequestStatus.AwaitingSecondApproval && !IsExpired(utcNow));
        if (approverUserId == OpenedByUserId || approverUserId == UserId)
            throw new DomainException("The second approval belongs to a second person.");
        Status = AccessRequestStatus.Approved;
        ApprovedByUserId = approverUserId;
        SecondMethod = evidence.Method;
        SecondReference = Checked(evidence.Reference);
        ApprovedAt = utcNow;
        PermitHash = permitHash;
        PermitExpiresAt = utcNow + PermitLifetime;
    }

    /// <summary>Uses the permit up.</summary>
    public void Complete(DateTime utcNow)
    {
        Require(Status == AccessRequestStatus.Approved && !IsExpired(utcNow));
        Status = AccessRequestStatus.Completed;
        EndedAt = utcNow;
    }

    /// <summary>True when this wrong code was one too many and ended the permit.</summary>
    public bool RegisterWrongPermit(DateTime utcNow)
    {
        Require(Status == AccessRequestStatus.Approved);
        if (++FailedAttempts < MaxFailedAttempts) return false;
        Cancel("PERMIT_ATTEMPTS", utcNow);
        return true;
    }

    public void Cancel(string reasonCode, DateTime utcNow)
    {
        Require(IsOpen);
        Status = AccessRequestStatus.Cancelled;
        EndedAt = utcNow;
        EndReasonCode = reasonCode;
    }

    private static string Checked(string reference) => reference.Trim() is { Length: > 0 and <= MaxReferenceLength } text
        ? text : throw new DomainException("A verification needs a reference to its record.");

    private void Require(bool allowed)
    {
        if (!allowed)
            throw new InvalidStateTransitionException($"The request is {Status} or has expired.", "ACCESS_REQUEST_STATE");
    }
}
