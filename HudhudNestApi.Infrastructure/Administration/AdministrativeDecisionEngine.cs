using System.Data;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Moderation;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Application.Services.ProviderOnboarding;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Services.Entities;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Persistence.Configurations;

namespace HudhudNestApi.Infrastructure.Administration;

/// <summary>
/// What one command is about to do: loaded inside the scope, not changed yet. <see cref="Apply"/> receives the decision's
/// id and changes tracked objects only.
/// </summary>
internal sealed record PlannedDecision(
    string Action, AdministrativeResourceType Type, Guid Id, int? GovernorateId, InterestedParties Parties,
    object VersionedEntity, Func<object> State, Func<Guid, Task> Apply)
{
    /// <summary>Best effort, after the commit.</summary>
    public Func<Task>? Notify { get; set; }
    public Guid? CaseId { get; init; }
    public Guid? OverridesDecisionId { get; init; }

    /// <summary>False only for a referral: stepping back from a conflict must always be possible.</summary>
    public bool ChecksConflicts { get; init; } = true;
}

/// <summary>
/// The pipeline of an administrative decision; the partial files beside it say what each command does. Every step runs
/// inside one transaction, and one SaveChanges writes the effect and the decision row together.
/// </summary>
internal sealed partial class AdministrativeDecisionEngine : IAdministrativeDecisionEngine
{
    private readonly AppDbContext _db;
    private readonly IUnitOfWork _uow;
    private readonly TimeProvider _clock;
    private readonly AdministrativeDecisionRecorder _recorder;
    private readonly AdministrativeRestrictionService _restrictions;
    private readonly ConflictOfInterestChecker _conflicts;
    private readonly IAgencyStandingPolicy _standing;
    private readonly ModerationCaseService _cases;
    private readonly ListingReportTransitions _reportTransitions;
    private readonly ListingReportNotifier _reportNotifier;
    private readonly ServiceProviderApproval _providerApproval;
    private readonly INotificationService _notifications;
    private readonly IAuditLogService _audit;
    private readonly ILogger<AdministrativeDecisionEngine> _logger;

    public AdministrativeDecisionEngine(
        AppDbContext db, IUnitOfWork uow, TimeProvider clock, AdministrativeDecisionRecorder recorder,
        AdministrativeRestrictionService restrictions, ConflictOfInterestChecker conflicts,
        IAgencyStandingPolicy standing, ModerationCaseService cases,
        ListingReportTransitions reportTransitions, ListingReportNotifier reportNotifier, ServiceProviderApproval providerApproval,
        INotificationService notifications, IAuditLogService audit, ILogger<AdministrativeDecisionEngine> logger)
    {
        _db = db;
        _uow = uow;
        _clock = clock;
        _recorder = recorder;
        _restrictions = restrictions;
        _conflicts = conflicts;
        _standing = standing;
        _cases = cases;
        _reportTransitions = reportTransitions;
        _reportNotifier = reportNotifier;
        _providerApproval = providerApproval;
        _notifications = notifications;
        _audit = audit;
        _logger = logger;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    public async Task<DecisionResultDto> ExecuteAsync(
        AdministrativeCommand command, AdminScope scope, DecisionContext context, CancellationToken ct = default)
    {
        var hash = context.IdempotencyKey is null ? null : RequestHash(command, scope);
        PlannedDecision plan;
        AdministrativeDecision decision;

        await _uow.BeginTransactionAsync(ct);
        try
        {
            if (context.IdempotencyKey is { } key)
            {
                await _uow.AcquireAdvisoryLockAsync(AdministrativeLocks.ForIdempotencyKey(scope.ActorId, key), ct);
                if (await FindReplayAsync(scope.ActorId, key, hash!, ct) is { } replay)
                {
                    await _uow.CommitTransactionAsync(ct);
                    return replay;
                }
            }

            foreach (var resource in await LockTargetsAsync(command, ct))
                await _uow.AcquireAdvisoryLockAsync(AdministrativeLocks.ForResource(resource.Type, resource.Id), ct);
            await EnsureAssignmentHoldsAsync(_db, scope, Now, ct);

            plan = await PlanAsync(command, scope, ct);

            var relations = plan.ChecksConflicts ? await _conflicts.FindAsync(scope.ActorId, plan.Parties, ct) : [];
            if (relations.Count > 0)
                throw new ConflictOfInterestException(plan.Type, plan.Id, relations, plan.Action);

            // Passing an item on is final for the governorate, whatever kind of decision it tries next.
            if (scope is AdminScope.Governorate && command is not ReferCommand && SubjectOf(plan.VersionedEntity) is { } subject)
                await EnsureNotReferredAsync(subject, ct);

            EnsureVersion(plan.VersionedEntity, ExpectedVersion(command));

            var id = Guid.NewGuid();
            var before = plan.State();
            await plan.Apply(id);
            Touch(plan.VersionedEntity);

            decision = _recorder.Add(id, new DecisionEntry(
                plan.Action, plan.Type, plan.Id, plan.GovernorateId, before, plan.State(),
                command.ReasonCode, command.Reason, plan.CaseId, plan.OverridesDecisionId), scope, context, hash);

            await SaveAsync(ct);
            await _uow.CommitTransactionAsync(ct);
        }
        catch (Exception ex)
        {
            await _uow.RollbackTransactionAsync(CancellationToken.None);
            _db.ChangeTracker.Clear();
            _db.Jurisdiction = null;
            if (ex is not ConflictOfInterestException conflict) throw;
            await RecordConflictAsync(conflict, scope);
            throw Conflicted();
        }

        var result = new DecisionResultDto(
            decision.Id, decision.ReferenceNumber, decision.Action, decision.OccurredAt, Version(plan.VersionedEntity), Replayed: false);
        await AfterCommitAsync(plan, decision, scope, context, ct);
        return result;
    }

    // ── Pipeline steps ───────────────────────────────────────────────────

    /// <summary>The key belongs to one person and one exact request. Reusing it for anything else is refused.</summary>
    private static string RequestHash(AdministrativeCommand command, AdminScope scope) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new { type = command.GetType().Name, scope = (scope as AdminScope.Governorate)?.GovernorateId, command = (object)command },
            AdministrativeDecisionRecorder.Json)));

    private async Task<DecisionResultDto?> FindReplayAsync(Guid actorId, Guid key, string hash, CancellationToken ct)
    {
        var earlier = await _db.AdministrativeDecisions.AsNoTracking()
            .SingleOrDefaultAsync(d => d.ActorUserId == actorId && d.IdempotencyKey == key, ct);
        if (earlier is null) return null;
        if (earlier.RequestHash != hash)
            throw new ConflictException("This idempotency key was already used for another request.", AdministrationErrorCodes.IdempotencyKeyReused);
        // The version may have moved on since; 0 tells the client to reload instead of deciding on a stale one.
        return new DecisionResultDto(earlier.Id, earlier.ReferenceNumber, earlier.Action, earlier.OccurredAt, 0, Replayed: true);
    }

    /// <summary>
    /// The scope was read before the transaction. Reading the row again with a share lock makes a revocation or a transfer
    /// that commits first win, and one that comes second wait until this decision is stored.
    /// </summary>
    internal static async Task EnsureAssignmentHoldsAsync(AppDbContext db, AdminScope scope, DateTime now, CancellationToken ct)
    {
        if (scope is not AdminScope.Governorate g) return;
        var rows = await db.Database.SqlQuery<int>($"""
            SELECT 1 AS "Value" FROM "AdministrativeAssignments"
            WHERE "Id" = {g.AssignmentId} AND "UserId" = {g.ActorId} AND "GovernorateId" = {g.GovernorateId}
              AND "Status" = 'Active' AND ("ExpiresAt" IS NULL OR "ExpiresAt" > {now})
            FOR SHARE
            """).ToListAsync(ct);
        if (rows.Count != 1)
            throw new ForbiddenException("Your assignment is no longer active.", AdministrationErrorCodes.AssignmentInactive);
    }

    private void EnsureVersion(object entity, uint? expected)
    {
        if (expected is { } version && version != Version(entity))
            throw new ConflictException("This item changed since you opened it. Reload it and decide again.", AdministrationErrorCodes.Concurrency);
    }

    private uint Version(object entity)
    {
        var entry = _db.Entry(entity);
        return entry.Metadata.FindProperty("xmin") is null ? 0 : (uint)entry.Property("xmin").CurrentValue!;
    }

    /// <summary>
    /// Every decision writes the resource's row, even one that changes nothing on it. An owner's edit that was loaded
    /// before the decision then fails its own version check instead of slipping past it.
    /// </summary>
    private void Touch(object entity)
    {
        var entry = _db.Entry(entity);
        if (entry.State == EntityState.Unchanged && entry.Metadata.FindProperty("UpdatedAt") is not null)
            entry.Property("UpdatedAt").IsModified = true;
    }

    private async Task SaveAsync(CancellationToken ct)
    {
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg)
        {
            if (pg.ConstraintName == AdministrationSchema.OverridesIndex)
                throw new ConflictException("This decision was already reversed.", AdministrationErrorCodes.DecisionAlreadyReversed);
            throw new ConflictException("Someone else decided at the same moment. Reload and try again.", AdministrationErrorCodes.Concurrency);
        }
    }

    /// <summary>
    /// The refusal must leave a trace although the decision was rolled back, so this is a transaction of its own. If it
    /// fails the answer is still a refusal: a referral that could not be stored never turns into a permission.
    /// </summary>
    private async Task RecordConflictAsync(ConflictOfInterestException conflict, AdminScope scope)
    {
        try
        {
            var exists = await _db.ConflictOfInterestReferrals.AnyAsync(r => r.UserId == scope.ActorId
                && r.ResourceType == conflict.Type && r.ResourceId == conflict.ResourceId && r.Status == ConflictReferralStatus.Open,
                CancellationToken.None);
            if (exists) return;
            _db.ConflictOfInterestReferrals.Add(ConflictOfInterestReferral.Open(
                conflict.Type, conflict.ResourceId, (scope as AdminScope.Governorate)?.AssignmentId, scope.ActorId,
                conflict.Relations, ConflictReferralOrigin.Detected, conflict.Action, Now));
            await _db.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            _db.ChangeTracker.Clear(); // The same attempt, twice at once: one row is enough.
        }
        catch (Exception ex)
        {
            _db.ChangeTracker.Clear();
            _logger.LogCritical(ex,
                "CONFLICT_REFERRAL_NOT_STORED. The decision was refused, but its referral was not saved. ActorId={ActorId}, Type={Type}, ResourceId={ResourceId}, Action={Action}",
                scope.ActorId, conflict.Type, conflict.ResourceId, conflict.Action);
        }
    }

    private async Task AfterCommitAsync(
        PlannedDecision plan, AdministrativeDecision decision, AdminScope scope, DecisionContext context, CancellationToken ct)
    {
        _logger.LogInformation("Administrative decision {Reference}. Action={Action}, Type={Type}, ResourceId={ResourceId}, Governorate={Governorate}",
            decision.ReferenceNumber, decision.Action, decision.ResourceType, decision.ResourceId, decision.ScopeGovernorateId);
        try
        {
            if (context.IpAddress is not null)
                await _audit.LogAsync(scope.ActorId, Domain.Audit.Constants.AuditActions.AdministrativeDecisionRecorded, context.IpAddress,
                    null, JsonSerializer.Serialize(new { decisionId = decision.Id, reference = decision.ReferenceNumber, action = decision.Action },
                        AdministrativeDecisionRecorder.Json), ct);
            if (plan.Notify is { } notify) await notify();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Follow-up of decision {Reference} failed; the decision itself is stored.", decision.ReferenceNumber);
        }
    }

    // ── Dispatch ─────────────────────────────────────────────────────────

    private static uint? ExpectedVersion(AdministrativeCommand command) => command switch
    {
        ResourceCommand c => c.ExpectedVersion,
        StartCaseCommand c => c.ExpectedVersion,
        DecideCaseCommand c => c.ExpectedVersion,
        ReportCommand c => c.ExpectedVersion,
        ApplicationCommand c => c.ExpectedVersion,
        ResolveReferralCommand c => c.ExpectedVersion,
        JurisdictionCommand c => c.ExpectedVersion,
        _ => null,
    };

    /// <summary>
    /// The rows a command can change, in one fixed order. A decision about a case or a report locks its listing as well,
    /// so a hide, a review and a relocation of the same listing never interleave.
    /// </summary>
    private async Task<IReadOnlyList<AdministrativeTarget>> LockTargetsAsync(AdministrativeCommand command, CancellationToken ct)
    {
        switch (command)
        {
            case ResourceCommand c: return [new(c.ResourceType, c.ResourceId)];
            case JurisdictionCommand c: return [new(c.ResourceType, c.ResourceId)];
            case ReferCommand c: return [new(c.ResourceType, c.ResourceId)];
            case ApplicationCommand c: return [new(AdministrativeResourceType.ProviderApplication, c.ApplicationId)];
            case ReviewVisibilityCommand c: return [new(AdministrativeResourceType.ServiceReview, c.ReviewId)];
            case ResolveReferralCommand c: return [new(AdministrativeResourceType.Referral, c.ReferralId)];
            case StartCaseCommand or DecideCaseCommand:
                var caseId = command is StartCaseCommand s ? s.CaseId : ((DecideCaseCommand)command).CaseId;
                var item = await _db.ModerationCases.AsNoTracking().SingleOrDefaultAsync(x => x.Id == caseId, ct);
                return item is null ? [] : [item.Target];
            case ReportCommand c:
                var report = await _db.ListingReports.AsNoTracking().Where(r => r.Id == c.ReportId)
                    .Select(r => new { r.PropertyId, r.ShortStayListingId }).SingleOrDefaultAsync(ct);
                if (report is null) return [];
                return [ListingTarget(report.PropertyId, report.ShortStayListingId), new(AdministrativeResourceType.ListingReport, c.ReportId)];
            case ReverseDecisionCommand c:
                var decision = await _db.AdministrativeDecisions.AsNoTracking().Where(d => d.Id == c.DecisionId)
                    .Select(d => new { d.ResourceType, d.ResourceId }).SingleOrDefaultAsync(ct);
                return decision is null ? [] : [new(decision.ResourceType, decision.ResourceId)];
            default: throw new NotSupportedException(command.GetType().Name);
        }
    }

    private Task<PlannedDecision> PlanAsync(AdministrativeCommand command, AdminScope scope, CancellationToken ct) => command switch
    {
        ResourceCommand { Action: AdministrativeAction.HideListing or AdministrativeAction.RestoreListing } c => PlanListingAsync(c, scope, ct),
        ResourceCommand { Action: AdministrativeAction.SuspendProvider or AdministrativeAction.ReactivateProvider or AdministrativeAction.RevokeProvider } c
            => PlanProviderAsync(c, scope, ct),
        ResourceCommand c => PlanAgencyAsync(c, scope, ct),
        StartCaseCommand c => PlanCaseStartAsync(c, scope, ct),
        DecideCaseCommand c => PlanCaseDecisionAsync(c, scope, ct),
        ReportCommand c => PlanReportAsync(c, scope, ct),
        ApplicationCommand c => PlanApplicationAsync(c, scope, ct),
        ReviewVisibilityCommand c => PlanReviewAsync(c, scope, ct),
        ReferCommand c => PlanReferAsync(c, scope, ct),
        ResolveReferralCommand c => PlanResolveReferralAsync(c, RequireCentral(scope), ct),
        JurisdictionCommand c => PlanJurisdictionAsync(c, RequireCentral(scope), ct),
        ReverseDecisionCommand c => PlanReverseAsync(c, RequireCentral(scope), ct),
        _ => throw new NotSupportedException(command.GetType().Name),
    };

    // ── Shared helpers ───────────────────────────────────────────────────

    /// <summary>What a review case can be about. A report names its listing itself; an application has no case.</summary>
    private static AdministrativeTarget? SubjectOf(object entity) => entity switch
    {
        Property p => new(AdministrativeResourceType.Property, p.Id),
        ShortStayListing l => new(AdministrativeResourceType.ShortStay, l.Id),
        Agency a => new(AdministrativeResourceType.Agency, a.Id),
        ServiceProvider s => new(AdministrativeResourceType.ServiceProvider, s.Id),
        ServiceReview r => new(AdministrativeResourceType.ServiceProvider, r.ServiceProviderId),
        _ => null,
    };

    private static AdminScope.Central RequireCentral(AdminScope scope) => scope as AdminScope.Central
        ?? throw new ForbiddenException("Only central administration can do this.", AdministrationErrorCodes.PermissionMissing);

    private static AdministrativeTarget ListingTarget(Guid? propertyId, Guid? stayId) => propertyId is { } p
        ? new(AdministrativeResourceType.Property, p)
        : new(AdministrativeResourceType.ShortStay, stayId ?? Guid.Empty);

    /// <summary>One answer for "does not exist", "elsewhere" and "has no governorate".</summary>
    internal static NotFoundException NotFound() => new("Resource not found.", AdministrationErrorCodes.NotFound);

    /// <summary>For everyone, central administrators too: another person decides, and until there is one nothing happens.</summary>
    private static ForbiddenException Conflicted() =>
        new("You cannot decide on this item. Another central administrator has to.", AdministrationErrorCodes.ConflictOfInterest);

    private static ConflictException CentralDecision() =>
        new("Central administration decided this. Refer it to them.", AdministrationErrorCodes.CentralDecision);

    private static RestrictionAuthority Authority(AdminScope scope) =>
        scope is AdminScope.Central ? RestrictionAuthority.Central : RestrictionAuthority.Provincial;

    private sealed class ConflictOfInterestException(
        AdministrativeResourceType type, Guid resourceId, IReadOnlyList<string> relations, string action) : Exception("Conflict of interest.")
    {
        public AdministrativeResourceType Type { get; } = type;
        public Guid ResourceId { get; } = resourceId;
        public IReadOnlyList<string> Relations { get; } = relations;
        public string Action { get; } = action;
    }
}
