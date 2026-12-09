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
        var graceDays = _options.Value.GracePeriodDays;
        c.After.Add(async () =>
        {
            var result = await _customer.SendAsync(
                LeadCustomerNoticeKind.ConfirmCompletion,
                new LeadCustomerNoticeContext(lead.Id, lead.ReferenceCode, lead.UserId, lead.Email, lead.Language, graceDays));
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
                    c.After.Add(async () =>
                    {
                        var r = await _customer.SendAsync(LeadCustomerNoticeKind.ClosedUnconfirmed,
                            new LeadCustomerNoticeContext(lead.Id, lead.ReferenceCode, lead.UserId, lead.Email, lead.Language, grace));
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

    private void QueueClosedNotices(Ctx c)
    {
        var reference = c.Lead.ReferenceCode;
        foreach (var a in c.Assignments.Where(a => a.Status == LeadAssignmentStatus.LeadClosed))
        {
            var id = a.Id;
            c.After.Add(() => NotifyOfficeAsync(id, NotificationType.LeadClosedForOffice, NotificationKeys.LeadClosedForOffice, reference, "lead-closed", CancellationToken.None));
        }
    }

    private async Task NotifyOfficeAsync(Guid assignmentId, NotificationType type, string key, string reference, string keyPrefix, CancellationToken ct)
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
                ApplicationTelemetry.RecordPublicLeadNotification("office_member", "sent");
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
