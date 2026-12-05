using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Application.Notifications.Localization;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Notifications.Enums;

namespace HudhudNestApi.Application.Agencies.Founding;

/// <summary>
/// Tells the office owner that the badge was granted or withdrawn. Called after the change is committed and never
/// throws: a notice that fails is logged and the change stays. The withdrawal notice never carries the reason (that is
/// an internal administrator note); it points the owner to contact the team instead.
/// </summary>
public sealed class FoundingOfficeNotifier
{
    private readonly INotificationService _notifications;
    private readonly ILogger<FoundingOfficeNotifier> _logger;

    public FoundingOfficeNotifier(INotificationService notifications, ILogger<FoundingOfficeNotifier> logger)
    {
        _notifications = notifications;
        _logger = logger;
    }

    public Task GrantedAsync(Agency agency, Guid eventId, CancellationToken ct)
        => SendAsync(agency, NotificationType.FoundingOfficeGranted, NotificationKeys.FoundingOfficeGranted, eventId, ct);

    public Task RevokedAsync(Agency agency, Guid eventId, CancellationToken ct)
        => SendAsync(agency, NotificationType.FoundingOfficeRevoked, NotificationKeys.FoundingOfficeRevoked, eventId, ct);

    private async Task SendAsync(Agency agency, NotificationType type, string key, Guid eventId, CancellationToken ct)
    {
        try
        {
            await _notifications.NotifyFoundingOfficeAsync(
                agency.OwnerUserId, type,
                NotificationText.Of(key, ("office", NotificationText.FromLiteral(agency.Name))),
                agency.Id, $"founding-office:{eventId:N}", ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Founding office notification failed. AgencyId={AgencyId}, Type={Type}", agency.Id, type);
        }
    }
}
