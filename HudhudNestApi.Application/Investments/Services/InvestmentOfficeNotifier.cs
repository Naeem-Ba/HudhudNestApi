using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Application.Notifications.Localization;
using HudhudNestApi.Domain.Investments.Entities;
using HudhudNestApi.Domain.Notifications.Enums;

namespace HudhudNestApi.Application.Investments.Services;

/// <summary>
/// Audit D-02: the office hears what the administrator decided about its project: returned (with the reason),
/// approved, or live. Goes to the office owner and to the member who created the project (never to an administrator
/// who created it on the office's behalf). Called after the decision is committed and never throws: a notice that
/// fails is logged and the decision stays.
/// </summary>
public sealed class InvestmentOfficeNotifier
{
    private readonly INotificationService _notifications;
    private readonly IAgencyRepository _agencies;
    private readonly ILogger<InvestmentOfficeNotifier> _logger;

    public InvestmentOfficeNotifier(
        INotificationService notifications, IAgencyRepository agencies, ILogger<InvestmentOfficeNotifier> logger)
    {
        _notifications = notifications;
        _agencies = agencies;
        _logger = logger;
    }

    public Task NotifyReturnedAsync(InvestmentProject project, string reason, CancellationToken ct) =>
        NotifyAsync(
            project, NotificationType.InvestmentOfficeReturned, NotificationKeys.InvestmentOfficeReturned,
            [("reason", NotificationText.FromLiteral(reason))], ct);

    public Task NotifyApprovedAsync(InvestmentProject project, CancellationToken ct) =>
        NotifyAsync(project, NotificationType.InvestmentOfficeApproved, NotificationKeys.InvestmentOfficeApproved, [], ct);

    public Task NotifyPublishedAsync(InvestmentProject project, CancellationToken ct) =>
        NotifyAsync(project, NotificationType.InvestmentOfficePublished, NotificationKeys.InvestmentOfficePublished, [], ct);

    private async Task NotifyAsync(
        InvestmentProject project,
        NotificationType type,
        string key,
        (string Name, object? Value)[] extra,
        CancellationToken ct)
    {
        try
        {
            if (project.OfferingAgencyId is not { } agencyId)
                return;

            var agency = await _agencies.GetByIdAsync(agencyId, ct);
            if (agency is null)
                return;

            var recipients = new HashSet<Guid> { agency.OwnerUserId };
            var creator = await _agencies.GetUserAccountAsync(project.CreatorUserId, ct);
            if (creator?.AgencyId == agencyId)
                recipients.Add(creator.Id);

            var args = new List<(string Name, object? Value)> { ("title", NotificationText.FromLiteral(project.Title)) };
            args.AddRange(extra);
            var message = NotificationText.Of(key, args.ToArray());

            // Every decision is its own notice (a project can be returned, fixed and returned again). A repeated
            // request cannot send a second one: the state machine refuses the same decision twice.
            var dedupeKey = $"ioff:{(int)type}:{project.Id:N}:{DateTime.UtcNow.Ticks}";

            foreach (var recipientId in recipients)
            {
                try
                {
                    await _notifications.NotifyInvestmentOfficeAsync(recipientId, type, message, project.Id, dedupeKey, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex,
                        "Investment office notification failed. ProjectId={ProjectId}, Type={Type}, RecipientId={RecipientId}",
                        project.Id, type, recipientId);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "Could not notify the offering office. ProjectId={ProjectId}, Type={Type}", project.Id, type);
        }
    }
}
