using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Observability;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Application.Notifications.Localization;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Leads;
using HudhudNestApi.Domain.Notifications.Enums;

namespace HudhudNestApi.Application.Leads;

public sealed record LeadCustomerActionResult(LeadLifecycleState State, bool Closed, bool Changed);

/// <summary>
/// Everything that changes a request as a whole after it was distributed: an office reporting completion, the customer's answer,
/// the grace period running out, and an administrator closing or reopening it.
///
/// The rules this class keeps in one place:
///  - An office reporting "completed" never closes the request. It starts the grace period (<see cref="LeadOptions.GracePeriodDays"/>),
///    asks the customer to confirm, and tells the other offices (without naming anyone) that it may be done.
///  - Only the customer, the grace period or an administrator closes a request. Closing by the grace period is recorded as
///    "completed, unconfirmed" and never counts as a confirmed success.
///  - Every change runs in one transaction under the per-request advisory lock (the same key as redistribution and escalation), is
///    written to the append-only <see cref="LeadLifecycleEvent"/> history and is idempotent: repeating it changes nothing.
///  - Notices go out after the commit, each with a dedupe key; a failed notice never undoes or blocks a change. No notice names an
///    office to another office or carries the customer's data.
/// The caller proves who is acting (an office member, the customer holding the tracking code or the account, an administrator).
/// </summary>
public sealed class LeadLifecycleService
{
    private readonly ILeadRepository _leads;
    private readonly IUnitOfWork _uow;
    private readonly IOptions<LeadOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILeadCustomerNotifier _customer;
    private readonly INotificationService _notifications;
    private readonly IAuditLogService _audit;
    private readonly ILogger<LeadLifecycleService> _logger;

    public LeadLifecycleService(
        ILeadRepository leads, IUnitOfWork uow, IOptions<LeadOptions> options, TimeProvider time, ILeadCustomerNotifier customer,
        INotificationService notifications, IAuditLogService audit, ILogger<LeadLifecycleService> logger)
    {
        _leads = leads; _uow = uow; _options = options; _time = time; _customer = customer;
        _notifications = notifications; _audit = audit; _logger = logger;
    }

    /// <summary>How old a completion or closure must be before the repair pass may re-send its customer notice (see <see cref="RepairNoticesAsync"/>).</summary>
    private static readonly TimeSpan CustomerNoticeRepairMinAge = TimeSpan.FromMinutes(10);

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    private sealed record Ctx(PublicLead Lead, IReadOnlyList<LeadAssignment> Assignments, List<Func<Task>> After)
    {
        public LeadLifecycleState State => LeadLifecycle.Compute(
            Lead, Assignments.Any(a => a.ViewedAt is not null), Assignments.Any(a => a.FirstContactedAt is not null));
    }

    /// <summary>Runs <paramref name="work"/> inside a transaction under the request's lock, then runs the queued notices after the commit.</summary>
    private async Task<T> LockedAsync<T>(Guid leadId, Func<Ctx, Task<T>> work, CancellationToken ct)
    {
        Ctx ctx;
        T result;
        await _uow.BeginTransactionAsync(ct);
        try
        {
            await _uow.AcquireAdvisoryLockAsync(LeadLocks.ForLead(leadId), ct);
            var lead = await _leads.GetLeadForUpdateAsync(leadId, ct) ?? throw new NotFoundException("الطلب غير موجود.");
            var assignments = await _leads.GetAssignmentsOfLeadForUpdateAsync(leadId, ct);
            ctx = new Ctx(lead, assignments, []);
            result = await work(ctx);
            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }

        foreach (var notice in ctx.After)
        {
            try { await notice(); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Lead lifecycle notice failed. LeadId={LeadId}", leadId);
            }
        }
        return result;
    }

    private Task AddEventAsync(
        Ctx c, LeadLifecycleEventType type, LeadEventSource source, Guid? actor, Guid? agencyId, LeadLifecycleState from, string? reason, DateTime now, CancellationToken ct)
        => _leads.AddLifecycleEventAsync(LeadLifecycleEvent.Create(c.Lead.Id, type, source, actor, agencyId, from, c.State, reason, now), ct);

    // ── An office changed the status of its assignment ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Called after an office saved a status change. Moving to Completed starts the grace period (once per request) and asks the
    /// customer to confirm; moving away from Completed withdraws it when no other office reported completion.
    /// </summary>
    public Task OnOfficeStatusChangedAsync(
        Guid assignmentId, Guid agencyId, Guid leadId, LeadAssignmentStatus previous, LeadAssignmentStatus current, Guid actorUserId, CancellationToken ct)
    {
        if (previous == current) return Task.CompletedTask;
        if (current != LeadAssignmentStatus.Completed && previous != LeadAssignmentStatus.Completed) return Task.CompletedTask;

        return LockedAsync(leadId, async c =>
        {
            if (c.Lead.IsClosed || c.Lead.PersonalDataErasedAt is not null) return 0;
            var now = Now;
            var before = c.State;

            if (current == LeadAssignmentStatus.Completed)
            {
                var started = c.Lead.StartCompletionGrace(now, _options.Value.GracePeriodDays);
                await AddEventAsync(c, LeadLifecycleEventType.CompletionReported, LeadEventSource.Office, actorUserId, agencyId, before, null, now, ct);
                if (started) QueueCompletionNotices(c, agencyId, assignmentId);
            }
            else if (!c.Assignments.Any(a => a.Status == LeadAssignmentStatus.Completed) && c.Lead.CancelCompletionGrace(now, disputedByCustomer: false))
            {
                await AddEventAsync(c, LeadLifecycleEventType.CompletionWithdrawn, LeadEventSource.Office, actorUserId, agencyId, before, null, now, ct);
            }

            return 0;
        }, ct);
    }

    private void QueueCompletionNotices(Ctx c, Guid completingAgencyId, Guid completingAssignmentId)
    {
        var lead = c.Lead;
        var state = c.State;
        var graceDays = _options.Value.GracePeriodDays;
        c.After.Add(async () =>
        {
            var result = await SendCustomerNoticeAsync(lead, LeadCustomerNoticeKind.ConfirmCompletion, graceDays, state);
            ApplicationTelemetry.RecordPublicLeadEscalation("completion_notice", result.ToString());
        });

        foreach (var other in c.Assignments.Where(a => a.AgencyId != completingAgencyId && a.Id != completingAssignmentId && a.IsOpen))
        {
            var assignmentId = other.Id;
            c.After.Add(() => NotifyOfficeAsync(assignmentId, NotificationType.LeadMaybeCompletedElsewhere,
                NotificationKeys.LeadMaybeCompletedElsewhere, lead.ReferenceCode, "lead-elsewhere", CancellationToken.None));
        }
    }

    // ── The customer's answer ───────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Applies what the customer said. <see cref="LeadCustomerOutcome.AgreedWithOffice"/> and <see cref="LeadCustomerOutcome.NoLongerNeeded"/>
    /// close the request (repeating the same one changes nothing; the other one after closing is a conflict).
    /// <see cref="LeadCustomerOutcome.StillSearching"/> and <see cref="LeadCustomerOutcome.NotSatisfiedWithContact"/> keep it open and stop
    /// an automatic close that was waiting for the customer; the second also leaves a note for administrators and tells them.
    /// </summary>
    public Task<LeadCustomerActionResult> ApplyCustomerActionAsync(Guid leadId, LeadCustomerOutcome action, string? note, CancellationToken ct)
    {
        if (!Enum.IsDefined(action)) throw new ValidationException("outcome", "الخيار غير صالح.", "LEAD_OUTCOME_INVALID");

        return LockedAsync(leadId, async c =>
        {
            var lead = c.Lead;
            var now = Now;
            var before = c.State;
            var closing = action is LeadCustomerOutcome.AgreedWithOffice or LeadCustomerOutcome.NoLongerNeeded;

            if (lead.PersonalDataErasedAt is not null)
                throw new ConflictException("بيانات هذا الطلب أُزيلت.", "LEAD_DATA_ERASED");

            if (lead.IsClosed)
            {
                if (closing && lead.CustomerOutcome == action) return new LeadCustomerActionResult(before, true, false);
                throw new ConflictException("الطلب مغلق أصلًا.", "LEAD_ALREADY_CLOSED");
            }

            if (closing)
            {
                lead.CloseByCustomer(action, now);
                await CloseAssignmentsAsync(c, now, ct);
                await AddEventAsync(c, LeadLifecycleEventType.CustomerClosed, LeadEventSource.Customer, lead.UserId, null, before, action.ToString(), now, ct);
                QueueClosedNotices(c);
                ApplicationTelemetry.RecordPublicLeadEscalation("customer_close", action.ToString());
                return new LeadCustomerActionResult(c.State, true, true);
            }

            var cancelled = lead.CancelCompletionGrace(now, disputedByCustomer: true);
            if (action == LeadCustomerOutcome.StillSearching)
            {
                if (!cancelled) return new LeadCustomerActionResult(before, false, false);
                await AddEventAsync(c, LeadLifecycleEventType.CustomerDisputedCompletion, LeadEventSource.Customer, lead.UserId, null, before, null, now, ct);
                return new LeadCustomerActionResult(c.State, false, true);
            }

            // NotSatisfiedWithContact: a note for administrators only. A repeat within minutes (a double click) is ignored.
            var cleaned = CleanNote(note);
            if (await _leads.HasRecentLifecycleEventAsync(lead.Id, LeadLifecycleEventType.CustomerFeedback, now.AddMinutes(-5), ct))
                return new LeadCustomerActionResult(before, false, false);
            await AddEventAsync(c, LeadLifecycleEventType.CustomerFeedback, LeadEventSource.Customer, lead.UserId, null, before, cleaned ?? "NotSatisfiedWithContact", now, ct);
            c.After.Add(() => NotifyAdminsFeedbackAsync(lead, now));
            return new LeadCustomerActionResult(c.State, false, true);
        }, ct);
    }

    /// <summary>Plain text for administrators: control characters removed, spaces collapsed, at most 500 characters. Never interpreted as markup.</summary>
    public static string? CleanNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note)) return null;
        var sb = new StringBuilder(note.Length);
        var lastWasSpace = false;
        foreach (var ch in note)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
            {
                if (!lastWasSpace && sb.Length > 0) sb.Append(' ');
                lastWasSpace = true;
                continue;
            }
            sb.Append(ch);
            lastWasSpace = false;
        }

        var text = sb.ToString().Trim();
        if (text.Length == 0) return null;
        return text.Length > LeadLifecycleEvent.ReasonMaxLength ? text[..LeadLifecycleEvent.ReasonMaxLength] : text;
    }

    // ── Time: the grace period ended, or a completion was saved without its grace period ───────────────────────────

    /// <summary>Closes the requests whose grace period ended without an answer, as "completed, unconfirmed". Returns how many.</summary>
    public async Task<int> CloseExpiredGracesAsync(int take, CancellationToken ct)
    {
        var closed = 0;
        foreach (var id in await _leads.GetGraceExpiredLeadIdsAsync(Now, take, ct))
        {
            try
            {
                var did = await LockedAsync(id, async c =>
                {
                    var now = Now;
                    var before = c.State;
                    if (!c.Lead.CloseAfterGrace(now)) return false;
                    await CloseAssignmentsAsync(c, now, ct);
                    await AddEventAsync(c, LeadLifecycleEventType.GraceExpiredClosed, LeadEventSource.System, null, null, before, null, now, ct);
                    QueueClosedNotices(c);
                    var lead = c.Lead;
                    var grace = _options.Value.GracePeriodDays;
                    var closedState = c.State;
                    c.After.Add(async () =>
                    {
                        var r = await SendCustomerNoticeAsync(lead, LeadCustomerNoticeKind.ClosedUnconfirmed, grace, closedState);
                        ApplicationTelemetry.RecordPublicLeadEscalation("closed_notice", r.ToString());
                    });
                    return true;
                }, ct);
                if (did)
                {
                    closed++;
                    ApplicationTelemetry.RecordPublicLeadEscalation("grace", "closed");
                    await _audit.LogAsync(null, AuditActions.LeadClosedAfterGrace, null, null, JsonSerializer.Serialize(new { leadId = id }), ct);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ApplicationTelemetry.RecordPublicLeadEscalation("grace", "failed");
                _logger.LogError(ex, "Closing after the grace period failed. LeadId={LeadId}", id);
            }
        }
        return closed;
    }

    /// <summary>Self-heals a completion that was saved but whose grace period never started (a crash between the two writes).</summary>
    public async Task<int> StartMissingGracesAsync(int take, CancellationToken ct)
    {
        var started = 0;
        foreach (var id in await _leads.GetCompletedWithoutGraceLeadIdsAsync(take, ct))
        {
            try
            {
                var did = await LockedAsync(id, async c =>
                {
                    if (c.Lead.IsClosed || c.Lead.GraceEndsAt is not null) return false;
                    var completed = c.Assignments.Where(a => a.Status == LeadAssignmentStatus.Completed).OrderBy(a => a.CompletionReportedAt).FirstOrDefault();
                    if (completed is null) return false;
                    var now = Now;
                    var before = c.State;
                    if (!c.Lead.StartCompletionGrace(now, _options.Value.GracePeriodDays)) return false;
                    await AddEventAsync(c, LeadLifecycleEventType.CompletionReported, LeadEventSource.System, null, completed.AgencyId, before, null, now, ct);
                    QueueCompletionNotices(c, completed.AgencyId, completed.Id);
                    return true;
                }, ct);
                if (did) started++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Starting the grace period failed. LeadId={LeadId}", id);
            }
        }
        return started;
    }

    // ── Administrator ───────────────────────────────────────────────────────────────────────────────────────────────

    public async Task<LeadLifecycleState> AdminCloseAsync(Guid leadId, Guid adminUserId, string reason, string? ip, CancellationToken ct)
    {
        var state = await LockedAsync(leadId, async c =>
        {
            var now = Now;
            var before = c.State;
            if (!c.Lead.CloseByAdmin(now)) throw new ConflictException("الطلب مغلق أصلًا.", "LEAD_ALREADY_CLOSED");
            await CloseAssignmentsAsync(c, now, ct);
            await AddEventAsync(c, LeadLifecycleEventType.AdminClosed, LeadEventSource.Admin, adminUserId, null, before, reason, now, ct);
            QueueClosedNotices(c);
            return c.State;
        }, ct);
        await _audit.LogAsync(adminUserId, AuditActions.LeadClosedByAdmin, ip, null, JsonSerializer.Serialize(new { leadId }), ct);
        return state;
    }

    public async Task<LeadLifecycleState> AdminReopenAsync(Guid leadId, Guid adminUserId, string reason, string? ip, CancellationToken ct)
    {
        var state = await LockedAsync(leadId, async c =>
        {
            var now = Now;
            var before = c.State;
            if (c.Lead.PersonalDataErasedAt is not null)
                throw new ConflictException("بيانات صاحب الطلب أُزيلت وفق سياسة الاحتفاظ، فلا يمكن إعادة فتحه.", "LEAD_DATA_ERASED");
            if (!c.Lead.Reopen(now)) throw new ConflictException("الطلب غير مغلق.", "LEAD_NOT_CLOSED");
            // Assignments come back to the state their own dates show. No assignment is created, so nobody gets a duplicate.
            foreach (var a in c.Assignments)
            {
                var previous = a.ReopenWithLead(now);
                if (previous is not null)
                    await _leads.AddStatusEventAsync(LeadStatusEvent.Create(a.Id, previous.Value, a.Status, LeadContactOutcome.None, adminUserId, now), ct);
            }
            await AddEventAsync(c, LeadLifecycleEventType.AdminReopened, LeadEventSource.Admin, adminUserId, null, before, reason, now, ct);
            return c.State;
        }, ct);
        await _audit.LogAsync(adminUserId, AuditActions.LeadReopenedByAdmin, ip, null, JsonSerializer.Serialize(new { leadId }), ct);
        return state;
    }

    // ── Shared pieces ───────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Moves every assignment the office still had open to "request closed"; those already completed or closed keep their own status.</summary>
    private async Task CloseAssignmentsAsync(Ctx c, DateTime now, CancellationToken ct)
    {
        foreach (var a in c.Assignments)
        {
            var previous = a.CloseWithLead(now);
            if (previous is not null)
                await _leads.AddStatusEventAsync(LeadStatusEvent.Create(a.Id, previous.Value, LeadAssignmentStatus.LeadClosed, LeadContactOutcome.None, null, now), ct);
        }
    }

    /// <summary>
    /// Sends one customer notice and records the outcome in the request's history (delivered or "no channel" = done; failed = the repair
    /// pass may try again a few times). Never throws: a notice must not undo or block the change that caused it.
    /// </summary>
    private async Task<LeadCustomerNoticeResult> SendCustomerNoticeAsync(PublicLead lead, LeadCustomerNoticeKind kind, int graceDays, LeadLifecycleState state)
    {
        var result = LeadCustomerNoticeResult.Failed;
        try
        {
            result = await _customer.SendAsync(kind, new LeadCustomerNoticeContext(lead.Id, lead.ReferenceCode, lead.UserId, lead.Email, lead.Language, graceDays));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Customer notice failed. LeadId={LeadId}, Kind={Kind}", lead.Id, kind);
        }

        try
        {
            var type = result == LeadCustomerNoticeResult.Failed ? LeadLifecycleEventType.CustomerNoticeFailed : LeadLifecycleEventType.CustomerNoticeSent;
            await _leads.AddLifecycleEventAsync(
                LeadLifecycleEvent.Create(lead.Id, type, LeadEventSource.System, null, null, state, state, kind.ToString(), Now), CancellationToken.None);
            await _uow.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Recording the customer notice outcome failed. LeadId={LeadId}, Kind={Kind}", lead.Id, kind);
        }
        return result;
    }

    // ── Repair: notices that did not go out ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Re-sends what a failed post-commit notice left undone, for requests whose completion or closure is recent
    /// (<see cref="LeadOptions.NoticeRepairHours"/>). Office and administrator notices are re-sent under the same dedupe key, so only a missing
    /// one is created. A customer notice is retried only when it never went out, at most <see cref="LeadOptions.MaxCustomerNoticeAttempts"/> times
    /// and not more often than every ten minutes (and never for a completion or closure younger than ten minutes), so nobody gets the same e-mail twice. Returns how many notices it re-sent.
    /// </summary>
    public async Task<int> RepairNoticesAsync(int take, CancellationToken ct)
    {
        var o = _options.Value;
        var now = Now;
        var repaired = 0;
        foreach (var id in await _leads.GetRecentLifecycleLeadIdsAsync(now.AddHours(-o.NoticeRepairHours), take, ct))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var lead = await _leads.FindLeadAsync(id, ct);
                if (lead is null || lead.PersonalDataErasedAt is not null) continue;
                var assignments = await _leads.GetAssignmentsOfLeadForUpdateAsync(id, ct);

                // Office notices: the same keys as the first attempt, so an existing notice is simply not created twice.
                if (lead.IsClosed)
                {
                    foreach (var a in assignments.Where(a => a.Status == LeadAssignmentStatus.LeadClosed))
                        await NotifyOfficeAsync(a.Id, NotificationType.LeadClosedForOffice, NotificationKeys.LeadClosedForOffice, lead.ReferenceCode, "lead-closed", ct, repair: true);
                }
                else if (lead.GraceEndsAt is not null)
                {
                    foreach (var a in assignments.Where(a => a.IsOpen))
                        await NotifyOfficeAsync(a.Id, NotificationType.LeadMaybeCompletedElsewhere, NotificationKeys.LeadMaybeCompletedElsewhere, lead.ReferenceCode, "lead-elsewhere", ct, repair: true);
                }

                LeadCustomerNoticeKind? kind = lead.IsClosed
                    ? (lead.ClosedReason == LeadClosedReason.GraceExpired ? LeadCustomerNoticeKind.ClosedUnconfirmed : null)
                    : (lead.GraceEndsAt is not null ? LeadCustomerNoticeKind.ConfirmCompletion : null);
                if (kind is null) continue;

                // The first send runs right after the commit and records its outcome only when it ends (an e-mail can take seconds), so
                // until then this request looks like "never sent". A pass inside that window would send the same notice a second time.
                // Leave a request alone until the completion or closure is old enough for the first send to have finished; a failed first
                // send is retried from the same point on, so nothing that failed is lost, only delayed by a few minutes.
                var triggeredAt = lead.IsClosed ? lead.ClosedAt : lead.CompletionReportedAt;
                if (triggeredAt is { } at && now - at < CustomerNoticeRepairMinAge) continue;

                var stats = await _leads.GetCustomerNoticeStatsAsync(id, kind.Value.ToString(), ct);
                if (stats.Sent > 0 || stats.Failed >= o.MaxCustomerNoticeAttempts) continue;
                if (stats.LastFailedAt is { } last && now - last < TimeSpan.FromMinutes(10)) continue;
                if (stats.Failed == 0 && lead.UserId is null && string.IsNullOrWhiteSpace(lead.Email)) continue;   // nothing to retry on: no account, no address

                var state = LeadLifecycle.Compute(lead, assignments.Any(a => a.ViewedAt is not null), assignments.Any(a => a.FirstContactedAt is not null));
                var result = await SendCustomerNoticeAsync(lead, kind.Value, o.GracePeriodDays, state);
                ApplicationTelemetry.RecordPublicLeadEscalation("notice_repair", result.ToString());
                repaired++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Repairing lead notices failed. LeadId={LeadId}", id);
            }
        }
        return repaired;
    }

    private void QueueClosedNotices(Ctx c)
    {
        var reference = c.Lead.ReferenceCode;
        foreach (var a in c.Assignments.Where(a => a.Status == LeadAssignmentStatus.LeadClosed))
        {
            var id = a.Id;
            c.After.Add(() => NotifyOfficeAsync(id, NotificationType.LeadClosedForOffice, NotificationKeys.LeadClosedForOffice, reference, "lead-closed", CancellationToken.None));
        }
    }

    private async Task NotifyOfficeAsync(Guid assignmentId, NotificationType type, string key, string reference, string keyPrefix, CancellationToken ct, bool repair = false)
    {
        var contact = await _leads.GetAssignmentContactAsync(assignmentId, ct);
        if (contact is null) return;
        var cap = Math.Max(1, _options.Value.MaxNotifyRecipientsPerOffice);
        var recipients = await _leads.GetNotificationRecipientsAsync(contact.AgencyId, contact.OwnerUserId, contact.NotifyMode, cap, ct);
        var text = NotificationText.Of(key, ("ref", NotificationText.FromLiteral(reference)));
        foreach (var userId in recipients.UserIds)
        {
            try
            {
                await _notifications.NotifyLeadLifecycleAsync(userId, type, text, assignmentId, $"{keyPrefix}:{assignmentId:N}:{userId:N}", ct);
                if (!repair) ApplicationTelemetry.RecordPublicLeadNotification("office_member", "sent");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ApplicationTelemetry.RecordPublicLeadNotification("office_member", "failed");
                _logger.LogError(ex, "Lead lifecycle notice to one member failed. AssignmentId={AssignmentId}, Type={Type}", assignmentId, type);
            }
        }
    }

    private async Task NotifyAdminsFeedbackAsync(PublicLead lead, DateTime now)
    {
        var text = NotificationText.Of(NotificationKeys.LeadCustomerFeedback, ("ref", NotificationText.FromLiteral(lead.ReferenceCode)));
        foreach (var adminId in await _leads.ListAdminIdsAsync(CancellationToken.None))
        {
            try
            {
                await _notifications.NotifyLeadLifecycleAsync(
                    adminId, NotificationType.LeadCustomerFeedback, text, lead.Id, $"lead-feedback:{lead.Id:N}:{now:yyyyMMdd}", CancellationToken.None);
                ApplicationTelemetry.RecordPublicLeadNotification("admin", "sent");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ApplicationTelemetry.RecordPublicLeadNotification("admin", "failed");
                _logger.LogError(ex, "Customer feedback notice failed. LeadId={LeadId}, AdminId={AdminId}", lead.Id, adminId);
            }
        }
    }
}
