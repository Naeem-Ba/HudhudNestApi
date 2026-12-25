using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Identity.Entities;

namespace HudhudNestApi.Infrastructure.Administration;

// Access that needs two central administrators: the first activation, and a new second factor after the device was lost.
internal sealed partial class AdministrativeAssignmentService
{
    public Task<AccessRequestDto> OpenAccessRequestAsync(
        OpenAccessRequest command, AdminScope.Central scope, DecisionContext context, CancellationToken ct = default) =>
        InTransactionAsync(command, scope, context, async (hash, changedUsers) =>
        {
            var now = Now;
            var assignment = await LoadAsync(command.AssignmentId, command.ExpectedVersion, scope, ct);
            await EnsureUnrelatedAsync(assignment, scope, ct);
            if (await OpenRequestAsync(assignment.Id, ct) is { } earlier)
            {
                if (!earlier.IsExpired(now))
                    throw new ConflictException("This assignment already has an open access request.", AdministrationErrorCodes.AccessRequestOpen);
                await EndRequestAsync(earlier, assignment, "EXPIRED", null, scope, context, null, ct);
            }

            var restores = false;
            if (command.Kind == AccessRequestKind.FirstActivation)
            {
                if (assignment.Status != AdministrativeAssignmentStatus.Pending)
                    throw new ConflictException("Only a pending assignment is activated for the first time.", AdministrationErrorCodes.AssignmentState);
                await EnsureMayServeAsync(assignment, ct);
                await FindReplacedAsync(assignment, command.ReplacesAssignmentId, ct);
            }
            else
            {
                if (assignment.Status is not (AdministrativeAssignmentStatus.Active or AdministrativeAssignmentStatus.Suspended))
                    throw new ConflictException("There is no access to recover.", AdministrationErrorCodes.AssignmentState);
                // A recovery that was cancelled or ran out left the assignment suspended for this reason alone. Without a
                // second factor nothing but another recovery or a revocation can follow it, so the last request decides.
                restores = assignment.Status == AdministrativeAssignmentStatus.Active
                    || await _db.AdministrativeAccessRequests.AsNoTracking().Where(r => r.AssignmentId == assignment.Id)
                        .OrderByDescending(r => r.OpenedAt).Select(r => r.Status == AccessRequestStatus.Cancelled && r.RestoresAssignment)
                        .FirstOrDefaultAsync(ct);
            }

            var request = AdministrativeAccessRequest.Open(command.Kind, assignment.Id, assignment.UserId, scope.ActorId, command.Channel,
                command.Evidence, command.Kind == AccessRequestKind.FirstActivation ? command.ReplacesAssignmentId : null, restores, now);
            _db.AdministrativeAccessRequests.Add(request);

            var before = State(assignment);
            if (assignment.Status == AdministrativeAssignmentStatus.Active) assignment.Suspend(now);
            Record("access.request", request, assignment, before, command.Kind == AccessRequestKind.FirstActivation ? "FIRST_ACTIVATION" : "MFA_RECOVERY",
                command.Reason, scope, context, hash);
            await SaveAsync(ct);

            if (command.Kind == AccessRequestKind.MfaRecovery)
                await EndAccessAsync(assignment.UserId, removeRole: false, changedUsers, ct, dropSecondFactor: true);
            return request.Id;
        }, NotifiedDtoAsync, ct);

    public async Task<ApprovedAccessDto> ApproveAccessRequestAsync(
        ApproveAccessRequest command, AdminScope.Central scope, DecisionContext context, CancellationToken ct = default)
    {
        string? issued = null;
        var request = await InTransactionAsync(command, scope, context, async (hash, changedUsers) =>
        {
            var (request, assignment) = await LoadRequestAsync(command.RequestId, command.ExpectedVersion, scope, ct);
            if (request.OpenedByUserId == scope.ActorId)
                throw new ForbiddenException("Another central administrator gives the second approval.", AdministrationErrorCodes.SecondApproverRequired);
            await EnsureUnrelatedAsync(assignment, scope, ct);
            await EnsureStillCentralAsync(request.OpenedByUserId, ct);
            await EnsureEstablishedAsync(request.OpenedByUserId, scope.ActorId, ct);
            await EnsureMayServeAsync(assignment, ct);
            if (request.Kind == AccessRequestKind.FirstActivation)
                await FindReplacedAsync(assignment, request.ReplacesAssignmentId, ct);

            var code = NewPermitCode();
            var before = State(assignment);
            request.Approve(scope.ActorId, command.Evidence, HashPermit(request.Id, code), Now);
            Record("access.approve", request, assignment, before, "SECOND_APPROVAL", command.Reason, scope, context, hash);
            await SaveAsync(ct);

            // Whatever factor and session existed before the approval is worth nothing after it.
            await EndAccessAsync(assignment.UserId, removeRole: false, changedUsers, ct, dropSecondFactor: true);
            issued = code;
            return request.Id;
        }, id => RequestDtoAsync(id, scope.ActorId, ct), ct);
        return new ApprovedAccessDto(request, issued);
    }

    public Task<AccessRequestDto> CancelAccessRequestAsync(
        CancelAccessRequest command, AdminScope.Central scope, DecisionContext context, CancellationToken ct = default) =>
        InTransactionAsync(command, scope, context, async (hash, _) =>
        {
            var (request, assignment) = await LoadRequestAsync(command.RequestId, command.ExpectedVersion, scope, ct);
            await EndRequestAsync(request, assignment, command.ReasonCode, command.Reason, scope, context, hash, ct);
            return request.Id;
        }, id => RequestDtoAsync(id, scope.ActorId, ct), ct);

    public async Task<RegionalPage<AccessRequestDto>> ListAccessRequestsAsync(
        AdminScope.Central scope, bool openOnly, RegionalPaging paging, CancellationToken ct = default)
    {
        var requests = _db.AdministrativeAccessRequests.AsNoTracking();
        if (openOnly) requests = requests.Where(r => r.Status == AccessRequestStatus.AwaitingSecondApproval || r.Status == AccessRequestStatus.Approved);
        var rows = await RequestRows(requests.OrderByDescending(r => r.OpenedAt).ThenBy(r => r.Id).Skip(paging.Skip).Take(paging.PageSize)).ToListAsync(ct);
        return new([.. rows.Select(r => ToDto(r, scope.ActorId))], paging.Page, paging.PageSize, await requests.CountAsync(ct));
    }

    // ── The person's side, called while the second factor is registered ──

    /// <summary>True for an account that may register a second factor only with a permit.</summary>
    internal async Task<bool> NeedsPermitAsync(ApplicationUser user) =>
        await _users.IsInRoleAsync(user, RoleNames.ProvinceAdmin) && !await _users.IsInRoleAsync(user, RoleNames.Admin);

    /// <summary>
    /// The request the code belongs to. One answer for every failure, and a wrong code is counted in a commit of its own.
    /// </summary>
    internal async Task<Guid> RequirePermitAsync(Guid userId, string? code, CancellationToken ct)
    {
        var id = await _db.AdministrativeAccessRequests.AsNoTracking()
            .Where(r => r.UserId == userId && r.Status == AccessRequestStatus.Approved).Select(r => (Guid?)r.Id).SingleOrDefaultAsync(ct)
            ?? throw PermitInvalid();

        await _uow.BeginTransactionAsync(ct);
        try
        {
            // Row lock: guesses sent in parallel are counted one after the other.
            var request = await _db.AdministrativeAccessRequests
                .FromSql($"""SELECT *, xmin FROM "AdministrativeAccessRequests" WHERE "Id" = {id} FOR UPDATE""").SingleAsync(ct);
            await _db.Entry(request).ReloadAsync(ct);
            var usable = request.Status == AccessRequestStatus.Approved && !request.IsExpired(Now);
            var matches = usable && CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(HashPermit(request.Id, code)), Encoding.ASCII.GetBytes(request.PermitHash!));
            if (usable && !matches && request.RegisterWrongPermit(Now))
            {
                var assignment = await _db.AdministrativeAssignments.SingleAsync(a => a.Id == request.AssignmentId, ct);
                _recorder.AddSystem(Entry("access.cancel", request, assignment, State(assignment), "PERMIT_ATTEMPTS", null), userId);
            }
            await _db.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
            return matches ? id : throw PermitInvalid();
        }
        catch (Exception ex) when (ex is not ConflictException)
        {
            await _uow.RollbackTransactionAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// The last step. The new factor, the used permit, the active assignment, the end of every session and the decision
    /// row are one commit; if any of them fails, nothing happened and the permit still works.
    /// </summary>
    internal async Task<IReadOnlyList<string>> CompleteAccessAsync(
        Guid requestId, string? code, ApplicationUser user, Func<Task<IReadOnlyList<string>>> enrol, CancellationToken ct)
    {
        IReadOnlyList<string> recoveryCodes = [];
        await RunInTransactionAsync(async changedUsers =>
        {
            var assignmentId = await _db.AdministrativeAccessRequests.AsNoTracking().Where(r => r.Id == requestId).Select(r => r.AssignmentId).SingleAsync(ct);
            var assignment = await LockedAssignmentAsync(assignmentId, ct);
            var request = await _db.AdministrativeAccessRequests.SingleAsync(r => r.Id == requestId, ct);
            await _db.Entry(request).ReloadAsync(ct);
            if (request.Status != AccessRequestStatus.Approved || request.IsExpired(Now) || request.UserId != user.Id
                || request.PermitHash != HashPermit(request.Id, code))
                throw PermitInvalid();

            await _refreshTokens.RevokeActiveTokensForUserAsync(user.Id, Now, null, ct); // The account's session lock comes before its row.
            await EnsureMayServeAsync(assignment, ct);
            recoveryCodes = await enrol();

            var before = State(assignment);
            if (request.Kind == AccessRequestKind.FirstActivation)
            {
                if (await FindReplacedAsync(assignment, request.ReplacesAssignmentId, ct) is { } current)
                {
                    // Two saves, one commit: the index would refuse two active rows even for a moment inside one batch.
                    var beforeCurrent = State(current);
                    current.ReplaceWith(assignment, "REPLACED", Now);
                    _recorder.AddSystem(new DecisionEntry("assignments.replace", AdministrativeResourceType.Assignment, current.Id, current.GovernorateId,
                        beforeCurrent, new { assignment = State(current), replacedBy = assignment.Id, accessRequestId = request.Id }, "REPLACED", null), user.Id);
                    await SaveAsync(ct);
                    await EndAccessAsync(current.UserId, removeRole: true, changedUsers, ct);
                }
                assignment.Activate(Now);
            }
            else if (request.RestoresAssignment && assignment.Status == AdministrativeAssignmentStatus.Suspended)
            {
                assignment.Activate(Now);
            }
            request.Complete(Now);
            _recorder.AddSystem(Entry("access.complete", request, assignment, before,
                request.Kind == AccessRequestKind.FirstActivation ? "FIRST_ACTIVATION" : "MFA_RECOVERY", null), user.Id);
            await SaveAsync(ct);
            await RotateStampAsync(user, changedUsers); // Signs the person out: the new factor is proved by a new sign-in.
        }, ct);
        SendNotice(user, SecurityAlertKind.AdminAccessRestored);
        return recoveryCodes;
    }

    // ── Rules ────────────────────────────────────────────────────────────

    /// <summary>What a person needs to serve, apart from the second factor.</summary>
    private async Task EnsureMayServeAsync(AdministrativeAssignment assignment, CancellationToken ct)
    {
        if (!_options.Enabled)
            throw new ConflictException("Regional administration is switched off.", AdministrationErrorCodes.RegionalDisabled);
        if (assignment.IsExpired(Now))
            throw new ConflictException("The assignment has expired.", AdministrationErrorCodes.AssignmentState);
        var user = await _users.FindByIdAsync(assignment.UserId.ToString()) ?? throw NotEligible("ACCOUNT_CLOSING");
        if (await FindProblemAsync(user, assignment.GovernorateId, ct) is { } problem)
            throw NotEligible(problem);
        if (!await _users.IsInRoleAsync(user, RoleNames.ProvinceAdmin))
            throw NotEligible("ROLE_MISSING");
    }

    /// <summary>The active administrator of the governorate, who must be exactly the one the approvers agreed to replace.</summary>
    private async Task<AdministrativeAssignment?> FindReplacedAsync(AdministrativeAssignment assignment, Guid? replaces, CancellationToken ct)
    {
        var current = await _db.AdministrativeAssignments.SingleOrDefaultAsync(a =>
            a.GovernorateId == assignment.GovernorateId && a.Status == AdministrativeAssignmentStatus.Active, ct);
        if (current?.Id == replaces) return current;
        throw replaces is null
            ? new ConflictException("This governorate already has an active administrator.", AdministrationErrorCodes.GovernorateAssigned)
            : new ConflictException("The current administrator changed meanwhile. Reload and decide again.", AdministrationErrorCodes.AssignmentChanged);
    }

    /// <summary>An approver with a relation to the person is no independent approver.</summary>
    private async Task EnsureUnrelatedAsync(AdministrativeAssignment assignment, AdminScope.Central scope, CancellationToken ct)
    {
        var relations = await _conflicts.FindAsync(scope.ActorId, new(AdministrativeResourceType.Assignment, assignment.Id, OwnerId: assignment.UserId), ct);
        if (relations.Count > 0)
            throw new ForbiddenException("You have a relation to this person. Another central administrator must approve.", AdministrationErrorCodes.ConflictOfInterest);
    }

    private async Task EnsureStillCentralAsync(Guid userId, CancellationToken ct)
    {
        if (!await _db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && !u.IsBanned
                && _db.UserRoles.Any(r => r.UserId == u.Id && _db.Roles.Any(x => x.Id == r.RoleId && x.Name == RoleNames.Admin)), ct))
            throw new ConflictException("The first approver is no longer a central administrator. Cancel the request and open a new one.",
                AdministrationErrorCodes.AccessRequestState);
    }

    /// <summary>
    /// Any administrator can give the Admin role, so one person could make a second account and approve with it. Nobody
    /// approves within <see cref="ApproverWaitingPeriod"/> of receiving the role: the other administrators were notified of
    /// it and have that time to object. This slows the misuse down and makes it visible; it does not make it impossible.
    /// </summary>
    private async Task EnsureEstablishedAsync(Guid first, Guid second, CancellationToken ct)
    {
        var since = Now - ApproverWaitingPeriod;
        const string admin = $"\"{RoleNames.Admin}\"";
        var (one, two) = (first.ToString(), second.ToString());
        if (await _db.AuditLogs.AsNoTracking().AnyAsync(l => l.Action == AuditActions.RoleChanged && l.Timestamp > since
                && l.NewValue != null && l.NewValue.Contains(admin) && (l.OldValue == null || !l.OldValue.Contains(admin))
                && (l.NewValue.Contains(one) || l.NewValue.Contains(two)), ct))
            throw new ForbiddenException("One of the two approvers became a central administrator only recently.", AdministrationErrorCodes.ApproverTooNew);
    }

    internal static readonly TimeSpan ApproverWaitingPeriod = TimeSpan.FromDays(7);

    private Task<AdministrativeAccessRequest?> OpenRequestAsync(Guid assignmentId, CancellationToken ct) =>
        _db.AdministrativeAccessRequests.SingleOrDefaultAsync(r => r.AssignmentId == assignmentId
            && (r.Status == AccessRequestStatus.AwaitingSecondApproval || r.Status == AccessRequestStatus.Approved), ct);

    private async Task<(AdministrativeAccessRequest, AdministrativeAssignment)> LoadRequestAsync(
        Guid id, uint expectedVersion, AdminScope.Central scope, CancellationToken ct)
    {
        var assignmentId = await _db.AdministrativeAccessRequests.AsNoTracking().Where(r => r.Id == id)
            .Select(r => (Guid?)r.AssignmentId).SingleOrDefaultAsync(ct) ?? throw AdministrativeDecisionEngine.NotFound();
        var assignment = await LockedAssignmentAsync(assignmentId, ct);
        if (assignment.UserId == scope.ActorId) throw NotEligible("SELF");
        var request = await _db.AdministrativeAccessRequests.SingleAsync(r => r.Id == id, ct);
        if ((uint)_db.Entry(request).Property("xmin").CurrentValue! != expectedVersion)
            throw new ConflictException("This request changed since you opened it. Reload and decide again.", AdministrationErrorCodes.Concurrency);
        return (request, assignment);
    }

    private async Task EndRequestAsync(AdministrativeAccessRequest request, AdministrativeAssignment assignment, string reasonCode, string? reason,
        AdminScope.Central scope, DecisionContext context, string? hash, CancellationToken ct)
    {
        var before = State(assignment);
        request.Cancel(reasonCode, Now);
        Record("access.cancel", request, assignment, before, reasonCode, reason, scope, context, hash);
        await SaveAsync(ct); // The index allows a new open request only after this one is closed.
    }

    private static ConflictException PermitInvalid() =>
        new("The activation permit is wrong, was used, or has expired. Ask central administration.", AdministrationErrorCodes.EnrolmentPermitInvalid);

    // ── Permit ───────────────────────────────────────────────────────────

    private const string PermitAlphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ"; // 32 signs, none that is read as another.

    /// <summary>12 signs of 5 random bits, in groups that can be read out on the phone.</summary>
    private static string NewPermitCode()
    {
        var signs = RandomNumberGenerator.GetItems<char>(PermitAlphabet, 12);
        return $"{new string(signs, 0, 4)}-{new string(signs, 4, 4)}-{new string(signs, 8, 4)}";
    }

    /// <summary>Bound to the request, and so to one account and one assignment.</summary>
    private static string HashPermit(Guid requestId, string? code)
    {
        var plain = new string([.. (code ?? string.Empty).ToUpperInvariant().Where(char.IsAsciiLetterOrDigit)]);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{requestId:N}:{plain}")));
    }

    // ── Record, notice, view ─────────────────────────────────────────────

    private static DecisionEntry Entry(string action, AdministrativeAccessRequest request, AdministrativeAssignment assignment, object before, string reasonCode, string? reason) =>
        new(action, AdministrativeResourceType.AccessRequest, request.Id, assignment.GovernorateId, new { assignment = before },
            new
            {
                assignment = State(assignment),
                request = new
                {
                    kind = request.Kind.ToString(),
                    status = request.Status.ToString(),
                    assignmentId = request.AssignmentId,
                    channel = request.Channel.ToString(),
                    firstApprover = request.OpenedByUserId,
                    firstMethod = request.FirstMethod.ToString(),
                    secondApprover = request.ApprovedByUserId,
                    secondMethod = request.SecondMethod?.ToString(),
                    replaces = request.ReplacesAssignmentId,
                },
            }, reasonCode, reason);

    private void Record(string action, AdministrativeAccessRequest request, AdministrativeAssignment assignment, object before,
        string reasonCode, string? reason, AdminScope.Central scope, DecisionContext context, string? hash) =>
        _recorder.Add(Guid.NewGuid(), Entry(action, request, assignment, before, reasonCode, reason), scope, context, hash);

    /// <summary>
    /// To the confirmed address only. Without one, the approvers tell the person themselves: the list shows
    /// PersonNotified = false.
    /// </summary>
    private void SendNotice(ApplicationUser user, SecurityAlertKind kind)
    {
        if (user is { EmailConfirmed: true, Email: { Length: > 0 } email })
            _alerts.Enqueue(new SecurityAlertRequest(kind, email, user.UserName ?? email));
        else
            _logger.LogWarning("No confirmed e-mail address for an administrator security notice. UserId={UserId}, Kind={Kind}", user.Id, kind);
    }

    private async Task<AccessRequestDto> NotifiedDtoAsync(Guid id)
    {
        var request = await _db.AdministrativeAccessRequests.AsNoTracking().SingleAsync(r => r.Id == id);
        if (request.Kind == AccessRequestKind.MfaRecovery && await _users.FindByIdAsync(request.UserId.ToString()) is { } user)
            SendNotice(user, SecurityAlertKind.AdminAccessSuspended);
        return await RequestDtoAsync(id, request.OpenedByUserId, CancellationToken.None);
    }

    private sealed record RequestRow(AdministrativeAccessRequest Request, uint Version, int GovernorateId, bool EmailConfirmed,
        Domain.Users.Entities.UserAccount? Account, Domain.Users.Entities.UserAccount? First, Domain.Users.Entities.UserAccount? Second);

    private IQueryable<RequestRow> RequestRows(IQueryable<AdministrativeAccessRequest> requests) => requests.Select(r => new RequestRow(
        r, EF.Property<uint>(r, "xmin"), _db.AdministrativeAssignments.Where(a => a.Id == r.AssignmentId).Select(a => a.GovernorateId).First(),
        _db.Users.IgnoreQueryFilters().Any(u => u.Id == r.UserId && u.EmailConfirmed),
        _db.UserAccounts.IgnoreQueryFilters().FirstOrDefault(u => u.Id == r.UserId),
        _db.UserAccounts.IgnoreQueryFilters().FirstOrDefault(u => u.Id == r.OpenedByUserId),
        _db.UserAccounts.IgnoreQueryFilters().FirstOrDefault(u => u.Id == r.ApprovedByUserId)));

    private async Task<AccessRequestDto> RequestDtoAsync(Guid id, Guid viewerId, CancellationToken ct) =>
        ToDto(await RequestRows(_db.AdministrativeAccessRequests.AsNoTracking().Where(r => r.Id == id)).SingleAsync(ct), viewerId);

    private AccessRequestDto ToDto(RequestRow row, Guid viewerId)
    {
        var r = row.Request;
        var expired = r.IsExpired(Now);
        return new AccessRequestDto(r.Id, r.Kind, r.Status, expired, r.AssignmentId, r.UserId, row.Account?.GetPublicName() ?? "-", row.GovernorateId,
            r.Channel, r.ReplacesAssignmentId, row.First?.GetPublicName() ?? "-", r.FirstMethod, r.FirstReference, r.OpenedAt,
            r.ApprovedByUserId is null ? null : row.Second?.GetPublicName() ?? "-", r.SecondMethod, r.SecondReference, r.ApprovedAt,
            r.PermitExpiresAt, r.EndedAt, r.EndReasonCode,
            r.Status == AccessRequestStatus.AwaitingSecondApproval && !expired && r.OpenedByUserId != viewerId && r.UserId != viewerId,
            row.EmailConfirmed, row.Version);
    }
}
