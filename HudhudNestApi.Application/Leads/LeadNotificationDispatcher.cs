using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Observability;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Application.Notifications.Localization;
using HudhudNestApi.Domain.Leads;

namespace HudhudNestApi.Application.Leads;

/// <summary>
/// Tells each assigned office's owner about its lead: one notice per assignment, never more. The notice key is the
/// assignment id, so a retry (a failed first try, the sweep, a double run) cannot send a second one; the language is the
/// recipient's own (resolved by the notification service); the text carries no personal data. Success and failure are
/// recorded on the assignment, and a failed one is retried by <see cref="SweepAsync"/>.
/// </summary>
public sealed class LeadNotificationDispatcher
{
    /// <summary>After this many failed tries the sweep stops; an administrator still sees the failure on the lead.</summary>
    public const int MaxAttempts = 8;

    private readonly ILeadRepository _leads;
    private readonly INotificationService _notifications;
    private readonly IUnitOfWork _uow;
    private readonly ILogger<LeadNotificationDispatcher> _logger;

    public LeadNotificationDispatcher(
        ILeadRepository leads, INotificationService notifications, IUnitOfWork uow, ILogger<LeadNotificationDispatcher> logger)
    {
        _leads = leads;
        _notifications = notifications;
        _uow = uow;
        _logger = logger;
    }

    /// <summary>Called right after a lead was committed. Never throws.</summary>
    public Task DispatchForLeadAsync(Guid leadId, CancellationToken ct)
        => RunAsync(leadId, DateTime.UtcNow.AddMinutes(1), 100, ct);

    /// <summary>
    /// Tells every administrator that a request found no eligible office, once per lead (the notice key is the lead id, so
    /// a repeat cannot send a second one). The text carries the kind and the reference only. Never throws: a failed notice
    /// is logged and the lead stays saved and visible in the admin list.
    /// </summary>
    public async Task NotifyAdminsUnassignedAsync(Guid leadId, LeadKind kind, string referenceCode, CancellationToken ct)
    {
        try
        {
            var adminIds = await _leads.ListAdminIdsAsync(ct);
            var text = NotificationText.Of(NotificationKeys.LeadUnassigned,
                ("kind", NotificationText.Of(kind == LeadKind.Buy ? NotificationKeys.LeadKindBuy : NotificationKeys.LeadKindRent)),
                ("ref", NotificationText.FromLiteral(referenceCode)));
            foreach (var adminId in adminIds)
            {
                try
                {
                    await _notifications.NotifyLeadUnassignedAsync(adminId, text, leadId, $"lead-unassigned:{leadId:N}", ct);
                    ApplicationTelemetry.RecordPublicLeadNotification("admin", "sent");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    ApplicationTelemetry.RecordPublicLeadNotification("admin", "failed");
                    _logger.LogError(ex, "Unassigned lead notification failed. LeadId={LeadId}, AdminId={AdminId}", leadId, adminId);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Could not notify admins of an unassigned lead. LeadId={LeadId}", leadId);
        }
    }

    /// <summary>Retries notices that were never stored (older than a minute so the first try is not raced).</summary>
    public Task<int> SweepAsync(int take, CancellationToken ct)
        => RunAsync(null, DateTime.UtcNow.AddMinutes(-1), take, ct);

    private async Task<int> RunAsync(Guid? leadId, DateTime createdBefore, int take, CancellationToken ct)
    {
        var sent = 0;
        try
        {
            var targets = await _leads.GetUnnotifiedAsync(leadId, MaxAttempts, createdBefore, take, ct);
            foreach (var target in targets)
            {
                if (await SendOneAsync(target, ct)) sent++;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Lead notification run failed. LeadId={LeadId}", leadId);
        }
        return sent;
    }

    private async Task<bool> SendOneAsync(LeadNotificationTarget target, CancellationToken ct)
    {
        string? failure = null;
        try
        {
            var kindKey = target.Kind == LeadKind.Buy ? NotificationKeys.LeadKindBuy : NotificationKeys.LeadKindRent;
            await _notifications.NotifyLeadReceivedAsync(
                target.OwnerUserId,
                NotificationText.Of(NotificationKeys.LeadReceived,
                    ("office", NotificationText.FromLiteral(target.AgencyName)),
                    ("kind", NotificationText.Of(kindKey)),
                    ("ref", NotificationText.FromLiteral(target.ReferenceCode))),
                target.AssignmentId,
                $"lead:{target.AssignmentId:N}",
                ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failure = ex.GetType().Name;
            _logger.LogError(ex, "Lead notification failed. AssignmentId={AssignmentId}", target.AssignmentId);
        }

        var assignment = await _leads.GetAssignmentForUpdateAsync(target.AssignmentId, ct);
        if (assignment is null) return false;
        ApplicationTelemetry.RecordPublicLeadNotification("office", failure is null ? "sent" : "failed");
        if (failure is null) assignment.MarkNotified(DateTime.UtcNow);
        else assignment.MarkNotifyFailed(failure, DateTime.UtcNow);
        await _uow.SaveChangesAsync(ct);
        return failure is null;
    }
}
