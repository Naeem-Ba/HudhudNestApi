using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Observability;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Application.Notifications.Localization;
using HudhudNestApi.Domain.Leads;

namespace HudhudNestApi.Application.Leads;

/// <summary>
/// Tells the people of each assigned office about its lead: one notice per person and assignment, never more. Who is told
/// depends on the office's <see cref="LeadNotifyMode"/>: the owner only, or the owner plus every member who can open the
/// inbox (see <see cref="ILeadRepository.GetNotificationRecipientsAsync"/>). The notice key is the assignment id for the owner
/// (unchanged since the first version, so nothing is sent twice after the upgrade) and assignment id + user id for the other
/// members, so a retry (a failed first try, the sweep, a double run) cannot send a second one to anybody. Each person is sent
/// to independently: one failure never blocks the others, and the assignment is marked as notified only when every person
/// was reached; otherwise it is marked as failed and the sweep tries again (the people already reached are not repeated). The
/// language is the recipient's own; the text carries no personal data of the visitor.
/// </summary>
public sealed class LeadNotificationDispatcher
{
    /// <summary>After this many failed tries the sweep stops; an administrator still sees the failure on the lead.</summary>
    public const int MaxAttempts = 8;

    private readonly ILeadRepository _leads;
    private readonly INotificationService _notifications;
    private readonly IUnitOfWork _uow;
    private readonly IOptions<LeadOptions> _options;
    private readonly ILogger<LeadNotificationDispatcher> _logger;

    public LeadNotificationDispatcher(
        ILeadRepository leads, INotificationService notifications, IUnitOfWork uow, IOptions<LeadOptions> options,
        ILogger<LeadNotificationDispatcher> logger)
    {
        _options = options;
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

    /// <summary>
    /// A request was made about a listing of a private owner (no office): tells that owner, generically, that there is interest.
    /// No data of the visitor, no count, and at most one notice per listing per day (the key carries the date), so a burst of
    /// requests cannot flood the owner. The request itself goes to the offices of the area as before; the owner never receives
    /// the visitor's data. Never throws.
    /// </summary>
    public async Task NotifyPrivateListingOwnerAsync(Guid propertyId, DateTime nowUtc, CancellationToken ct)
    {
        try
        {
            var property = await _leads.GetPropertyInfoAsync(propertyId, ct);
            if (property is null || property.AgencyId is not null || property.OwnerId is not { } ownerId) return;
            await _notifications.NotifyListingInterestAsync(
                ownerId,
                NotificationText.Of(NotificationKeys.ListingInterest, ("title", NotificationText.FromLiteral(property.Title))),
                propertyId,
                $"listing-interest:{propertyId:N}:{nowUtc:yyyyMMdd}",
                ct);
            ApplicationTelemetry.RecordPublicLeadNotification("listing_owner", "sent");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ApplicationTelemetry.RecordPublicLeadNotification("listing_owner", "failed");
            _logger.LogError(ex, "Listing owner notification failed. PropertyId={PropertyId}", propertyId);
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

    /// <summary>The notice key of one person: the owner keeps the original key, everyone else gets the user id appended.</summary>
    public static string NoticeKey(Guid assignmentId, Guid userId, Guid ownerUserId)
        => userId == ownerUserId ? $"lead:{assignmentId:N}" : $"lead:{assignmentId:N}:{userId:N}";

    private async Task<bool> SendOneAsync(LeadNotificationTarget target, CancellationToken ct)
    {
        string? failure = null;
        try
        {
            var cap = Math.Max(1, _options.Value.MaxNotifyRecipientsPerOffice);
            var recipients = await _leads.GetNotificationRecipientsAsync(target.AgencyId, target.OwnerUserId, target.NotifyMode, cap, ct);
            if (recipients.EligibleTotal > cap)
            {
                ApplicationTelemetry.RecordPublicLeadNotification("office", "recipients_capped");
                _logger.LogWarning(
                    "Lead notification recipients capped. AgencyId={AgencyId}, Eligible={Eligible}, Cap={Cap}",
                    target.AgencyId, recipients.EligibleTotal, cap);
            }

            if (recipients.UserIds.Count == 0)
            {
                failure = "NoEligibleRecipient";
                _logger.LogWarning("No usable recipient for a lead notification. AssignmentId={AssignmentId}", target.AssignmentId);
            }

            var kindKey = target.Kind == LeadKind.Buy ? NotificationKeys.LeadKindBuy : NotificationKeys.LeadKindRent;
            var text = NotificationText.Of(NotificationKeys.LeadReceived,
                ("office", NotificationText.FromLiteral(target.AgencyName)),
                ("kind", NotificationText.Of(kindKey)),
                ("ref", NotificationText.FromLiteral(target.ReferenceCode)));

            foreach (var userId in recipients.UserIds)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await _notifications.NotifyLeadReceivedAsync(
                        userId, text, target.AssignmentId, NoticeKey(target.AssignmentId, userId, target.OwnerUserId), ct);
                    ApplicationTelemetry.RecordPublicLeadNotification("office_member", "sent");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failure ??= ex.GetType().Name;
                    ApplicationTelemetry.RecordPublicLeadNotification("office_member", "failed");
                    _logger.LogError(ex, "Lead notification failed for one recipient. AssignmentId={AssignmentId}, UserId={UserId}",
                        target.AssignmentId, userId);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            failure ??= ex.GetType().Name;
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
