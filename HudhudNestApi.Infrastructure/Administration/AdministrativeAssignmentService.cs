using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Identity.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Persistence.Configurations;

namespace HudhudNestApi.Infrastructure.Administration;

/// <summary>
/// Who administers which governorate. Role, session stamp, assignment and decision rows share one transaction; the
/// database's two partial unique indexes have the last word when two central administrators act together.
/// </summary>
internal sealed partial class AdministrativeAssignmentService : IAdministrativeAssignmentService
{
    private readonly AppDbContext _db;
    private readonly IUnitOfWork _uow;
    private readonly UserManager<ApplicationUser> _users;
    private readonly ConflictOfInterestChecker _conflicts;
    private readonly AdministrativeDecisionRecorder _recorder;
    private readonly IUserSecurityStampCacheInvalidator _stampCache;
    private readonly IRefreshTokenRepository _refreshTokens;
    private readonly ISecurityAlertDispatcher _alerts;
    private readonly TimeProvider _clock;
    private readonly RegionalAdministrationOptions _options;
    private readonly ILogger<AdministrativeAssignmentService> _logger;

    public AdministrativeAssignmentService(
        AppDbContext db, IUnitOfWork uow, UserManager<ApplicationUser> users, ConflictOfInterestChecker conflicts,
        AdministrativeDecisionRecorder recorder, IUserSecurityStampCacheInvalidator stampCache,
        IRefreshTokenRepository refreshTokens, ISecurityAlertDispatcher alerts, TimeProvider clock,
        IOptionsSnapshot<RegionalAdministrationOptions> options, ILogger<AdministrativeAssignmentService> logger)
    {
        _db = db;
        _uow = uow;
        _users = users;
        _conflicts = conflicts;
        _recorder = recorder;
        _stampCache = stampCache;
        _refreshTokens = refreshTokens;
        _alerts = alerts;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    public Task<bool> HasOpenAssignmentAsync(Guid userId, CancellationToken ct = default) =>
        _db.AdministrativeAssignments.AsNoTracking().AnyAsync(a => a.UserId == userId
            && (a.Status == AdministrativeAssignmentStatus.Pending || a.Status == AdministrativeAssignmentStatus.Active
                || a.Status == AdministrativeAssignmentStatus.Suspended), ct);

    public async Task EnsureNoOpenAssignmentAsync(Guid userId, CancellationToken ct = default)
    {
        if (_db.Database.IsNpgsql()) // Some test hosts run without PostgreSQL, where there is nothing to lock.
            await _uow.AcquireAdvisoryLockAsync(AdministrativeLocks.ForPerson(userId), ct);
        if (await HasOpenAssignmentAsync(userId, ct))
            throw new ConflictException("لديك تكليف إداري مفتوح. تنهيه الإدارة المركزية أولاً.", AdministrationErrorCodes.UserHasOpenAssignment);
    }

    public async Task<AssignmentCandidateDto> InspectCandidateAsync(Guid userId, int governorateId, CancellationToken ct = default)
    {
        var user = await _users.FindByIdAsync(userId.ToString()) ?? throw AdministrativeDecisionEngine.NotFound();
        await EnsureGovernorateAsync(governorateId, ct);
        var problem = await FindProblemAsync(user, governorateId, ct);
        return new AssignmentCandidateDto(userId, await NameAsync(userId, ct), problem is null, problem, user.TwoFactorEnabled,
            await _conflicts.FindLocalInterestsAsync(userId, governorateId, ct));
    }

    public Task<AssignmentDto> CreateAsync(CreateAssignment command, AdminScope.Central scope, DecisionContext context, CancellationToken ct = default) =>
        InTransactionAsync(command, scope, context, async (hash, changedUsers) =>
        {
            if (command.UserId == scope.ActorId)
                throw NotEligible("SELF");
            await _uow.AcquireAdvisoryLockAsync(AdministrativeLocks.ForPerson(command.UserId), ct);
            await EnsureGovernorateAsync(command.GovernorateId, ct);
            var user = await _users.FindByIdAsync(command.UserId.ToString()) ?? throw AdministrativeDecisionEngine.NotFound();
            if (await HasOpenAssignmentAsync(command.UserId, ct))
                throw new ConflictException("This person already has an open assignment.", AdministrationErrorCodes.UserAssigned);
            if (await FindProblemAsync(user, command.GovernorateId, ct) is { } problem)
                throw NotEligible(problem);

            // The list comes from the server. The flag only says that whoever assigns has seen it.
            var interests = await _conflicts.FindLocalInterestsAsync(command.UserId, command.GovernorateId, ct);
            if (interests.Count > 0 && !command.LocalInterestAcknowledged)
                throw new ConflictException($"This person has interests in the governorate: {string.Join(", ", interests)}.",
                    AdministrationErrorCodes.InterestsNotAcknowledged);

            var assignment = AdministrativeAssignment.Create(command.UserId, command.GovernorateId, scope.ActorId, command.ExpiresAt,
                interests, interests.Count > 0 && command.LocalInterestAcknowledged, Now);
            _db.AdministrativeAssignments.Add(assignment);
            Record("assignments.create", assignment, null, "ASSIGNED", command.Reason, scope, context, hash, new { interests });
            await SaveAsync(ct);

            // The role alone opens nothing but the second-factor enrolment and the "what is missing" page.
            await SetRoleAsync(user, add: true, changedUsers);
            return assignment.Id;
        }, id => ToDtoAsync(id, ct), ct);

    public Task<AssignmentDto> ChangeAsync(ChangeAssignment command, AdminScope.Central scope, DecisionContext context, CancellationToken ct = default) =>
        InTransactionAsync(command, scope, context, async (hash, changedUsers) =>
        {
            var assignment = await LoadAsync(command.AssignmentId, command.ExpectedVersion, scope, ct);
            var before = State(assignment);
            string action;
            switch (command.Transition)
            {
                case AssignmentTransition.Suspend:
                    action = "assignments.suspend";
                    assignment.Suspend(Now);
                    break;
                case AssignmentTransition.Reactivate:
                    action = "assignments.reactivate";
                    if (assignment.Status != AdministrativeAssignmentStatus.Suspended)
                        throw new ConflictException("Only a suspended assignment can be reactivated.", AdministrationErrorCodes.AssignmentState);
                    if (await OpenRequestAsync(assignment.Id, ct) is { Kind: AccessRequestKind.MfaRecovery })
                        throw new ConflictException("A recovery of this access is open. It ends the suspension, or cancel it first.", AdministrationErrorCodes.AccessRequestOpen);
                    await EnsureMayServeAsync(assignment, ct);
                    if (!await _db.Users.AsNoTracking().AnyAsync(u => u.Id == assignment.UserId && u.TwoFactorEnabled, ct))
                        throw new ConflictException("This person has no second factor. Open an access recovery.", AdministrationErrorCodes.AssignmentMfaNotReady);
                    assignment.Activate(Now);
                    break;
                default:
                    action = "assignments.revoke";
                    if (await OpenRequestAsync(assignment.Id, ct) is { } open)
                        await EndRequestAsync(open, assignment, "ASSIGNMENT_REVOKED", null, scope, context, null, ct);
                    assignment.Revoke(command.ReasonCode, Now);
                    break;
            }
            Record(action, assignment, before, command.ReasonCode, command.Reason, scope, context, hash, null);
            await SaveAsync(ct);

            if (command.Transition != AssignmentTransition.Reactivate)
                await EndAccessAsync(assignment.UserId, removeRole: command.Transition == AssignmentTransition.Revoke, changedUsers, ct);
            return assignment.Id;
        }, id => ToDtoAsync(id, ct), ct);

    // ── Transaction ──────────────────────────────────────────────────────

    /// <param name="work">Does the change and returns the id of the row its decision is about.</param>
    /// <param name="view">Builds the answer from that id after the commit, for a repeated request as well.</param>
    private async Task<T> InTransactionAsync<T>(
        object command, AdminScope.Central scope, DecisionContext context,
        Func<string?, HashSet<Guid>, Task<Guid>> work, Func<Guid, Task<T>> view, CancellationToken ct)
    {
        var hash = context.IdempotencyKey is null ? null : Convert.ToHexString(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(new { type = command.GetType().Name, command }, AdministrativeDecisionRecorder.Json)));
        var resourceId = Guid.Empty;
        await RunInTransactionAsync(async changedUsers =>
        {
            if (context.IdempotencyKey is { } key)
            {
                await _uow.AcquireAdvisoryLockAsync(AdministrativeLocks.ForIdempotencyKey(scope.ActorId, key), ct);
                var earlier = await _db.AdministrativeDecisions.AsNoTracking()
                    .SingleOrDefaultAsync(d => d.ActorUserId == scope.ActorId && d.IdempotencyKey == key, ct);
                if (earlier is not null)
                {
                    if (earlier.RequestHash != hash)
                        throw new ConflictException("This idempotency key was already used for another request.", AdministrationErrorCodes.IdempotencyKeyReused);
                    resourceId = earlier.ResourceId;
                    return;
                }
            }
            resourceId = await work(hash, changedUsers);
        }, ct);
        return await view(resourceId);
    }

    private async Task RunInTransactionAsync(Func<HashSet<Guid>, Task> work, CancellationToken ct)
    {
        var changedUsers = new HashSet<Guid>();
        await _uow.BeginTransactionAsync(ct);
        try
        {
            await work(changedUsers);
            await _uow.CommitTransactionAsync(ct);
        }
        catch (Exception ex)
        {
            await _uow.RollbackTransactionAsync(CancellationToken.None);
            _db.ChangeTracker.Clear();
            // Another sign-in, refresh or sign-out of the same account held its session lock too long. Nothing changed.
            if (ex is PostgresException { SqlState: PostgresErrorCodes.LockNotAvailable })
                throw new ConflictException("The account is busy. Try again.", AdministrationErrorCodes.Concurrency);
            throw;
        }

        // After the commit, so nobody can cache the old stamp again in between. The regional surfaces read the database and
        // do not depend on it, so a cache that is down must not report a stored change as failed.
        foreach (var userId in changedUsers)
        {
            try
            {
                await _stampCache.InvalidateAsync(userId, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Security stamp cache not cleared after an assignment change; other endpoints accept the old token until the entry expires. UserId={UserId}", userId);
            }
        }
    }

    /// <summary>Governorate lock first, then the row, so a transfer and a revocation of the same governorate take turns.</summary>
    private async Task<AdministrativeAssignment> LoadAsync(Guid id, uint expectedVersion, AdminScope.Central scope, CancellationToken ct)
    {
        var assignment = await LockedAssignmentAsync(id, ct);
        if (assignment.UserId == scope.ActorId)
            throw NotEligible("SELF");
        if ((uint)_db.Entry(assignment).Property("xmin").CurrentValue! != expectedVersion)
            throw new ConflictException("This assignment changed since you opened it. Reload and decide again.", AdministrationErrorCodes.AssignmentChanged);
        return assignment;
    }

    private async Task<AdministrativeAssignment> LockedAssignmentAsync(Guid id, CancellationToken ct)
    {
        var governorateId = await _db.AdministrativeAssignments.AsNoTracking().Where(a => a.Id == id)
            .Select(a => (int?)a.GovernorateId).SingleOrDefaultAsync(ct) ?? throw AdministrativeDecisionEngine.NotFound();
        await _uow.AcquireAdvisoryLockAsync(AdministrativeLocks.ForGovernorate(governorateId), ct);
        return await _db.AdministrativeAssignments.SingleAsync(a => a.Id == id, ct);
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg)
        {
            throw pg.ConstraintName switch
            {
                AdministrationSchema.ActivePerGovernorateIndex =>
                    new ConflictException("This governorate already has an active administrator.", AdministrationErrorCodes.GovernorateAssigned),
                AdministrationSchema.OpenPerUserIndex =>
                    new ConflictException("This person already has an open assignment.", AdministrationErrorCodes.UserAssigned),
                AdministrationSchema.OpenAccessRequestIndex =>
                    new ConflictException("This assignment already has an open access request.", AdministrationErrorCodes.AccessRequestOpen),
                _ => new ConflictException("Someone else changed this at the same moment. Reload and try again.", AdministrationErrorCodes.Concurrency),
            };
        }
    }

    private void Record(string action, AdministrativeAssignment assignment, object? before, string reasonCode, string? reason,
        AdminScope.Central scope, DecisionContext context, string? hash, object? details) =>
        _recorder.Add(Guid.NewGuid(), new DecisionEntry(action, AdministrativeResourceType.Assignment, assignment.Id, assignment.GovernorateId,
            before ?? new { }, new { assignment = State(assignment), details }, reasonCode, reason), scope, context, hash);

    private static object State(AdministrativeAssignment a) => new { status = a.Status.ToString(), userId = a.UserId, expiresAt = a.ExpiresAt };

    // ── Rules ────────────────────────────────────────────────────────────

    private static ConflictException NotEligible(string why) =>
        new($"This person cannot be assigned: {why}.", AdministrationErrorCodes.AssigneeNotEligible);

    private async Task EnsureGovernorateAsync(int governorateId, CancellationToken ct)
    {
        if (!await _db.Governorates.AsNoTracking().AnyAsync(g => g.Id == governorateId && g.IsActive, ct))
            throw new ConflictException("The governorate does not exist.", AdministrationErrorCodes.UnknownGovernorate);
    }

    private async Task<string?> FindProblemAsync(ApplicationUser user, int governorateId, CancellationToken ct)
    {
        if (user.IsBanned) return "BANNED";
        if (!user.EmailConfirmed && !user.PhoneNumberConfirmed) return "NOT_CONFIRMED";
        if (await _users.IsInRoleAsync(user, RoleNames.Admin)) return "IS_CENTRAL_ADMIN";
        // Whatever the office's state: its owner has an interest in every decision about its competitors.
        if (await _db.Agencies.AsNoTracking().AnyAsync(a => a.OwnerUserId == user.Id && a.GovernorateId == governorateId, ct)) return "OWNS_LOCAL_OFFICE";
        var profile = await _db.UserAccounts.AsNoTracking().Where(u => u.Id == user.Id)
            .Select(u => new { u.IsDeleted, u.DeletionScheduledFor }).SingleOrDefaultAsync(ct);
        return profile is null || profile.IsDeleted || profile.DeletionScheduledFor is not null ? "ACCOUNT_CLOSING" : null;
    }

    // ── Access ───────────────────────────────────────────────────────────

    /// <summary>Ends every open session, hands unfinished reviews back to the queue, and takes the role when the assignment is over.</summary>
    private async Task EndAccessAsync(Guid userId, bool removeRole, HashSet<Guid> changedUsers, CancellationToken ct, bool dropSecondFactor = false)
    {
        // First, because the account's session lock always comes before its row.
        await _refreshTokens.RevokeActiveTokensForUserAsync(userId, Now, null, ct);

        foreach (var item in await _db.ModerationCases.Where(c => c.AssignedToUserId == userId && c.Status == ModerationCaseStatus.InReview).ToListAsync(ct))
            item.Unassign();
        await SaveAsync(ct);

        // A disabled account is hidden by the query filter, but its role and stamp must still change.
        var user = await _db.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == userId, ct);
        if (dropSecondFactor) user.TwoFactorEnabled = false;
        if (removeRole) await SetRoleAsync(user, add: false, changedUsers);
        else await RotateStampAsync(user, changedUsers);
    }

    private async Task SetRoleAsync(ApplicationUser user, bool add, HashSet<Guid> changedUsers)
    {
        var has = await _users.IsInRoleAsync(user, RoleNames.ProvinceAdmin);
        if (add && !has) Require(await _users.AddToRoleAsync(user, RoleNames.ProvinceAdmin));
        if (!add && has)
        {
            Require(await _users.RemoveFromRoleAsync(user, RoleNames.ProvinceAdmin));
            // Same rule as the general role endpoint: an account never ends up with no role at all.
            if ((await _users.GetRolesAsync(user)).Count == 0) Require(await _users.AddToRoleAsync(user, RoleNames.User));
        }
        await RotateStampAsync(user, changedUsers);
    }

    private async Task RotateStampAsync(ApplicationUser user, HashSet<Guid> changedUsers)
    {
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        user.UpdatedAt = Now;
        Require(await _users.UpdateAsync(user));
        changedUsers.Add(user.Id);
    }

    private static void Require(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new ConflictException("The account was changed by someone else. Reload and try again.", AdministrationErrorCodes.Concurrency);
    }

    // ── Views ────────────────────────────────────────────────────────────

    private async Task<string> NameAsync(Guid userId, CancellationToken ct) =>
        (await _db.UserAccounts.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, ct))?.GetPublicName() ?? "-";

    private async Task<AssignmentDto> ToDtoAsync(Guid id, CancellationToken ct)
    {
        var row = await Rows(_db, _db.AdministrativeAssignments.AsNoTracking().Where(a => a.Id == id)).SingleAsync(ct);
        return ToDto(row, Now);
    }

    internal sealed record Row(AdministrativeAssignment Assignment, uint Version, Domain.Users.Entities.UserAccount? Account, bool Enrolled);

    internal static IQueryable<Row> Rows(AppDbContext db, IQueryable<AdministrativeAssignment> query) => query.Select(a => new Row(
        a, EF.Property<uint>(a, "xmin"),
        db.UserAccounts.IgnoreQueryFilters().FirstOrDefault(u => u.Id == a.UserId),
        db.Users.IgnoreQueryFilters().Any(u => u.Id == a.UserId && u.TwoFactorEnabled)));

    internal static AssignmentDto ToDto(Row row, DateTime now)
    {
        var a = row.Assignment;
        return new AssignmentDto(a.Id, a.UserId, row.Account?.GetPublicName() ?? "-", a.GovernorateId, a.Status, a.IsOpen && a.IsExpired(now),
            row.Enrolled, a.ActivatedAt, a.ExpiresAt, a.EndedAt, a.EndReasonCode, a.ReplacedByAssignmentId,
            a.DetectedInterests?.Split(',') ?? [], a.CreatedAt, row.Version);
    }
}
