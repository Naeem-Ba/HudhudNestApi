using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;

namespace HudhudNestApi.Application.Administration;

public sealed record CreateAssignment(
    Guid UserId, int GovernorateId, DateTime? ExpiresAt, string Reason, bool LocalInterestAcknowledged);

/// <summary>
/// The first of two approvals. For a first activation it may name the administrator who is replaced; for a recovery it
/// suspends the assignment and ends the old second factor and every session at once.
/// </summary>
public sealed record OpenAccessRequest(
    Guid AssignmentId, uint ExpectedVersion, AccessRequestKind Kind, AccessRequestChannel Channel, IdentityEvidence Evidence,
    Guid? ReplacesAssignmentId, string Reason);

public sealed record ApproveAccessRequest(Guid RequestId, uint ExpectedVersion, IdentityEvidence Evidence, string Reason);

public sealed record CancelAccessRequest(Guid RequestId, uint ExpectedVersion, string ReasonCode, string Reason);

public enum AssignmentTransition { Suspend = 1, Reactivate = 2, Revoke = 3 }

public sealed record ChangeAssignment(
    Guid AssignmentId, uint ExpectedVersion, AssignmentTransition Transition, string ReasonCode, string Reason);

public sealed record AssignmentDto(
    Guid Id, Guid UserId, string UserName, int GovernorateId, AdministrativeAssignmentStatus Status, bool IsExpired,
    bool MfaEnrolled, DateTime? ActivatedAt, DateTime? ExpiresAt, DateTime? EndedAt, string? EndReasonCode,
    Guid? ReplacedByAssignmentId, IReadOnlyList<string> DetectedInterests, DateTime CreatedAt, uint Version);

public sealed record AccessRequestDto(
    Guid Id, AccessRequestKind Kind, AccessRequestStatus Status, bool IsExpired, Guid AssignmentId, Guid UserId, string UserName, int GovernorateId,
    AccessRequestChannel Channel, Guid? ReplacesAssignmentId,
    string OpenedByName, IdentityVerificationMethod FirstMethod, string FirstReference, DateTime OpenedAt,
    string? ApprovedByName, IdentityVerificationMethod? SecondMethod, string? SecondReference, DateTime? ApprovedAt,
    DateTime? PermitExpiresAt, DateTime? EndedAt, string? EndReasonCode, bool CanApprove, bool PersonNotified, uint Version);

/// <param name="PermitCode">
/// Shown this once, to the second approver, who hands it over through the channel they verified. Null when the same
/// request is repeated: a lost code is not shown again, the access request is cancelled and opened anew.
/// </param>
public sealed record ApprovedAccessDto(AccessRequestDto Request, string? PermitCode);

/// <summary>What the server knows about a candidate before anyone is assigned.</summary>
public sealed record AssignmentCandidateDto(
    Guid UserId, string UserName, bool Eligible, string? NotEligibleReason, bool MfaEnrolled, IReadOnlyList<string> LocalInterests);

/// <summary>
/// The assignment lifecycle. Central administrators only. Role, session invalidation, assignment row and decision row
/// change in one transaction.
/// </summary>
public interface IAdministrativeAssignmentService
{
    Task<AssignmentCandidateDto> InspectCandidateAsync(Guid userId, int governorateId, CancellationToken ct = default);
    Task<AssignmentDto> CreateAsync(CreateAssignment command, AdminScope.Central scope, DecisionContext context, CancellationToken ct = default);
    Task<AssignmentDto> ChangeAsync(ChangeAssignment command, AdminScope.Central scope, DecisionContext context, CancellationToken ct = default);

    /// <summary>
    /// The only way to a first activation and to a new second factor: two central administrators, then the person with
    /// the one-time permit. See <see cref="AdministrativeAccessRequest"/>.
    /// </summary>
    Task<AccessRequestDto> OpenAccessRequestAsync(OpenAccessRequest command, AdminScope.Central scope, DecisionContext context, CancellationToken ct = default);
    Task<ApprovedAccessDto> ApproveAccessRequestAsync(ApproveAccessRequest command, AdminScope.Central scope, DecisionContext context, CancellationToken ct = default);
    Task<AccessRequestDto> CancelAccessRequestAsync(CancelAccessRequest command, AdminScope.Central scope, DecisionContext context, CancellationToken ct = default);
    Task<RegionalPage<AccessRequestDto>> ListAccessRequestsAsync(AdminScope.Central scope, bool openOnly, RegionalPaging paging, CancellationToken ct = default);

    /// <summary>True while the account holds a Pending, Active or Suspended assignment.</summary>
    Task<bool> HasOpenAssignmentAsync(Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Holds the person's lock until the caller's transaction ends, then refuses with 409 while an assignment is open. An
    /// assignment cannot appear between this check and the caller's commit.
    /// </summary>
    Task EnsureNoOpenAssignmentAsync(Guid userId, CancellationToken ct = default);
}
