using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Observability;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Application.Notifications.Localization;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Leads;
using HudhudNestApi.Domain.Notifications.Enums;

namespace HudhudNestApi.Application.Leads;

/// <summary>Counts of one pass of the escalation job; the job logs them and the tests assert them.</summary>
public sealed record LeadEscalationRunResult(
    int Examined, int Escalated, int FlaggedUnhandled, int FlaggedOverdue, int CustomerNotices, int Failed, int GracesClosed = 0, int GracesStarted = 0, int NoticesRepaired = 0);

/// <summary>
/// The three stages that keep a public request from being forgotten. Every stage happens once per request and is stored on the
/// request, so a restart or a second instance resumes where the first stopped and never repeats a step. None of them closes a
/// request and none of them promises the customer an answer.
///
///  Stage 1  Nobody viewed the request for <see cref="LeadOptions.EscalateAfterHours"/>: add qualified offices by the same rules
///           as the first distribution (never one already on it, never a blocked or ineligible one), at most
///           <see cref="LeadOptions.MaxEscalationRounds"/> rounds and <see cref="LeadOptions.MaxOfficesPerLeadTotal"/> offices in
///           total. Records an audit entry and tells the administrators once. When no office exists the request stays open and
///           the administrator is told why.
///  Stage 2  No office reported contact within <see cref="LeadOptions.UnhandledAfterWorkingDays"/> working days: the request counts
///           as unhandled (admin list + one admin notice). No offices are added automatically. The customer is told we are
///           still following the request.
///  Stage 3  The response target (<see cref="LeadOptions.ResponseTargetWorkingDays"/> working days) passed without contact: the
///           breach is recorded and the administrators get a prominent notice. Never closes the request.
///
/// Concurrency: one pass at a time across instances (a database advisory lock held by the hosted service), and each request is
/// handled in its own transaction under the same per-request advisory lock the manual redistribution uses, so a manual
/// redistribution and the job cannot add the same office twice.
/// </summary>
public sealed class LeadEscalationService
{
    private static readonly TimeSpan RecheckInterval = TimeSpan.FromMinutes(10);

    private readonly ILeadRepository _leads;
    private readonly LeadDistributionService _distribution;
    private readonly LeadNotificationDispatcher _dispatcher;
    private readonly LeadWorkingCalendar _calendar;
    private readonly LeadLifecycleService _lifecycle;
    private readonly ILeadCustomerNotifier _customer;
    private readonly INotificationService _notifications;
    private readonly IAuditLogService _audit;
    private readonly IUnitOfWork _uow;
    private readonly IOptions<LeadOptions> _options;
    private readonly TimeProvider _time;
    private readonly ILogger<LeadEscalationService> _logger;

    public LeadEscalationService(
        ILeadRepository leads, LeadDistributionService distribution, LeadNotificationDispatcher dispatcher, LeadWorkingCalendar calendar,
        LeadLifecycleService lifecycle, ILeadCustomerNotifier customer, INotificationService notifications, IAuditLogService audit, IUnitOfWork uow,
        IOptions<LeadOptions> options, TimeProvider time, ILogger<LeadEscalationService> logger)
    {
        _leads = leads; _distribution = distribution; _dispatcher = dispatcher; _calendar = calendar; _lifecycle = lifecycle; _customer = customer;
        _notifications = notifications; _audit = audit; _uow = uow; _options = options; _time = time; _logger = logger;
    }

    /// <summary>The per-request lock key shared with the manual redistribution and every lifecycle change.</summary>
    public static long LeadLockKey(Guid leadId) => LeadLocks.ForLead(leadId);

    public async Task<LeadEscalationRunResult> RunBatchAsync(CancellationToken ct)
    {
        var o = _options.Value;
        if (!o.EscalationEnabled) return new LeadEscalationRunResult(0, 0, 0, 0, 0, 0);

        var now = _time.GetUtcNow().UtcDateTime;

        // Closing and completion first: a request whose grace period ended is closed before anything else looks at it.
        var gracesStarted = await _lifecycle.StartMissingGracesAsync(o.EscalationBatchSize, ct);
        var gracesClosed = await _lifecycle.CloseExpiredGracesAsync(o.EscalationBatchSize, ct);
        var noticesRepaired = await _lifecycle.RepairNoticesAsync(o.EscalationBatchSize, ct);

        var ids = await _leads.GetEscalationCandidateIdsAsync(
            now.AddDays(-o.EscalationHorizonDays), now - RecheckInterval, o.MaxEscalationRounds, o.EscalationBatchSize, ct);

        int escalated = 0, unhandled = 0, overdue = 0, notices = 0, failed = 0;
        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var step = await ProcessAsync(id, now, ct);
                if (step.Escalated) escalated++;
                if (step.Unhandled) unhandled++;
                if (step.Overdue) overdue++;
                if (step.CustomerNotice) notices++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                ApplicationTelemetry.RecordPublicLeadEscalation("run", "failed");
                _logger.LogError(ex, "Lead escalation failed for one request. LeadId={LeadId}", id);
            }
        }

        ApplicationTelemetry.RecordPublicLeadEscalation("run", "completed");
        return new LeadEscalationRunResult(ids.Count, escalated, unhandled, overdue, notices, failed, gracesClosed, gracesStarted, noticesRepaired);
    }

    private sealed record Step(bool Escalated, bool Unhandled, bool Overdue, bool CustomerNotice);

    private async Task<Step> ProcessAsync(Guid leadId, DateTime now, CancellationToken ct)
    {
        var o = _options.Value;
        PublicLead lead;
        LeadEscalationOutcome? escalation = null;
        var addedOffices = false;
        var flaggedUnhandled = false;
        var flaggedOverdue = false;
        var needsCustomerNotice = false;

        await _uow.BeginTransactionAsync(ct);
        try
        {
            await _uow.AcquireAdvisoryLockAsync(LeadLockKey(leadId), ct);
            lead = await _leads.GetLeadForUpdateAsync(leadId, ct) ?? throw new InvalidOperationException("Lead vanished.");
            lead.MarkEscalationChecked(now);

            var facts = await _leads.GetEscalationFactsAsync(leadId, ct);
            if (lead.PersonalDataErasedAt is null && !lead.IsClosed && !facts.AnyContacted && !facts.AnyCompleted)
            {
                // Stage 1: nobody has even looked at it.
                var since = lead.LastEscalatedAt is { } last && last > lead.CreatedAt ? last : lead.CreatedAt;
                if (!facts.AnyViewed && lead.EscalationRounds < o.MaxEscalationRounds && now >= since.AddHours(o.EscalateAfterHours))
                {
                    escalation = await EscalateAsync(lead, facts, now, ct);
                    addedOffices = escalation == LeadEscalationOutcome.AddedOffices;
                }

                // Stage 2: no office has reported contact for the threshold (in working days).
                if (lead.UnhandledSince is null && now >= _calendar.AddWorkingDays(lead.CreatedAt, o.UnhandledAfterWorkingDays))
                    flaggedUnhandled = lead.MarkUnhandled(now);
                // The customer notice is retried until a channel delivers (or none exists), also on later passes.
                needsCustomerNotice = lead.UnhandledSince is not null && lead.CustomerFollowUpNoticeAt is null;

                // Stage 3: the response target passed.
                var target = lead.ResponseTargetAt ?? _calendar.AddWorkingDays(lead.CreatedAt, o.ResponseTargetWorkingDays);
                if (lead.ResponseTargetBreachedAt is null && now >= target)
                    flaggedOverdue = lead.MarkResponseTargetBreached(now);
            }

            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }

        // Everything below happens after the commit: a failed notice never undoes a stage, and each notice has a dedupe key so a
        // retry (the next pass does not repeat a stage, but a crash between commit and notice can) never sends twice.
        if (escalation is { } outcome)
        {
            ApplicationTelemetry.RecordPublicLeadEscalation("unviewed", outcome.ToString());
            await _audit.LogAsync(null, AuditActions.LeadEscalated, null, null,
                JsonSerializer.Serialize(new { leadId = lead.Id, round = lead.EscalationRounds, outcome = outcome.ToString() }), ct);
            await NotifyAdminsAsync(lead, EscalatedKey(outcome), NotificationType.LeadEscalated,
                $"lead-escalated:{lead.Id:N}:{lead.EscalationRounds}", ("hours", o.EscalateAfterHours), ct);
            if (addedOffices) await _dispatcher.DispatchForLeadAsync(lead.Id, ct);
        }

        var customerNotice = false;
        if (flaggedUnhandled)
        {
            ApplicationTelemetry.RecordPublicLeadEscalation("unhandled", "flagged");
            await _audit.LogAsync(null, AuditActions.LeadFlaggedUnhandled, null, null, JsonSerializer.Serialize(new { leadId = lead.Id }), ct);
            await NotifyAdminsAsync(lead, NotificationKeys.LeadUnhandled, NotificationType.LeadUnhandled,
                $"lead-unhandled:{lead.Id:N}", ("days", o.UnhandledAfterWorkingDays), ct);
        }

        if (needsCustomerNotice) customerNotice = await NotifyCustomerAsync(lead, now, ct);

        if (flaggedOverdue)
        {
            ApplicationTelemetry.RecordPublicLeadEscalation("overdue", "flagged");
            await _audit.LogAsync(null, AuditActions.LeadResponseTargetBreached, null, null, JsonSerializer.Serialize(new { leadId = lead.Id }), ct);
            await NotifyAdminsAsync(lead, NotificationKeys.LeadResponseOverdue, NotificationType.LeadResponseOverdue,
                $"lead-overdue:{lead.Id:N}", ("days", o.ResponseTargetWorkingDays), ct);
        }

        return new Step(escalation is not null, flaggedUnhandled, flaggedOverdue, customerNotice);
    }

    private static string EscalatedKey(LeadEscalationOutcome outcome) => outcome switch
    {
        LeadEscalationOutcome.AddedOffices => NotificationKeys.LeadEscalatedAdded,
        LeadEscalationOutcome.LimitReached => NotificationKeys.LeadEscalatedLimit,
        _ => NotificationKeys.LeadEscalatedNone,
    };

    /// <summary>Stage 1 inside the transaction: adds qualified offices by the first distribution's rules, within the total cap.</summary>
    private async Task<LeadEscalationOutcome> EscalateAsync(PublicLead lead, LeadEscalationFacts facts, DateTime now, CancellationToken ct)
    {
        var o = _options.Value;
        var room = o.MaxOfficesPerLeadTotal - facts.TotalAssignments;
        var outcome = LeadEscalationOutcome.LimitReached;
        if (room > 0)
        {
            var assigned = (await _leads.GetAssignedAgencyIdsAsync(lead.Id, ct)).ToHashSet();
            var added = await _distribution.DistributeAsync(lead, assigned, Math.Min(room, o.MaxOfficesPerLead), null, now, ct);
            outcome = added > 0 ? LeadEscalationOutcome.AddedOffices : LeadEscalationOutcome.NoOfficeAvailable;
        }

        lead.RecordEscalation(outcome, now);
        return outcome;
    }

    private async Task NotifyAdminsAsync(
        PublicLead lead, string key, NotificationType type, string dedupeKey, (string Name, object Value) extra, CancellationToken ct)
    {
        try
        {
            var text = NotificationText.Of(key,
                ("kind", NotificationText.Of(lead.Kind == LeadKind.Buy ? NotificationKeys.LeadKindBuy : NotificationKeys.LeadKindRent)),
                ("ref", NotificationText.FromLiteral(lead.ReferenceCode)),
                (extra.Name, extra.Value));
            foreach (var adminId in await _leads.ListAdminIdsAsync(ct))
            {
                try
                {
                    await _notifications.NotifyLeadLifecycleAsync(adminId, type, text, lead.Id, dedupeKey, ct);
                    ApplicationTelemetry.RecordPublicLeadNotification("admin", "sent");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    ApplicationTelemetry.RecordPublicLeadNotification("admin", "failed");
                    _logger.LogError(ex, "Lead lifecycle notice failed. LeadId={LeadId}, Type={Type}, AdminId={AdminId}", lead.Id, type, adminId);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Could not notify administrators. LeadId={LeadId}, Type={Type}", lead.Id, type);
        }
    }

    /// <summary>The customer is told once; a failed channel is retried by a later pass, a missing channel is settled at once.</summary>
    private async Task<bool> NotifyCustomerAsync(PublicLead lead, DateTime now, CancellationToken ct)
    {
        try
        {
            var result = await _customer.SendAsync(
                LeadCustomerNoticeKind.StillFollowing,
                new LeadCustomerNoticeContext(lead.Id, lead.ReferenceCode, lead.UserId, lead.Email, lead.Language), ct);
            ApplicationTelemetry.RecordPublicLeadEscalation("customer_notice", result.ToString());
            if (result == LeadCustomerNoticeResult.Failed) return false;

            // Delivered, or there is no channel (the tracking page carries the same words): either way it is done.
            var stored = await _leads.GetLeadForUpdateAsync(lead.Id, ct);
            if (stored is not null && stored.MarkCustomerFollowUpSent(now)) await _uow.SaveChangesAsync(ct);
            return result == LeadCustomerNoticeResult.Delivered;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ApplicationTelemetry.RecordPublicLeadEscalation("customer_notice", "failed");
            _logger.LogError(ex, "Customer follow-up notice failed. LeadId={LeadId}", lead.Id);
            return false;
        }
    }
}
