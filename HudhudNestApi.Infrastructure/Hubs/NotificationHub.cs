using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Notifications.Interfaces;

namespace HudhudNestApi.Infrastructure.Hubs;

/// <summary>
/// SignalR hub for authenticated real-time notifications.
/// Each authenticated connection joins group: user_{userId}.
/// </summary>
[Authorize]
public sealed class NotificationHub : Hub
{
    public const string ReceiveNotificationEvent = "ReceiveNotification";
    public const string UnreadCountChangedEvent = "UnreadCountChanged";

    /// <summary>A message arrived for the user: ids only, the open conversation page re-fetches (P25-D02).</summary>
    public const string MessageReceivedEvent = "MessageReceived";

    /// <summary>Sent to every connection of the user when notifications were marked read elsewhere.</summary>
    public const string NotificationsReadEvent = "NotificationsRead";

    private readonly INotificationService _notifications;
    private readonly ILogger<NotificationHub> _logger;

    public NotificationHub(
        INotificationService notifications,
        ILogger<NotificationHub> logger)
    {
        _notifications = notifications;
        _logger = logger;
    }

    public override async Task OnConnectedAsync()
    {
        var userId = GetCurrentUserIdText();

        if (string.IsNullOrWhiteSpace(userId))
        {
            _logger.LogWarning(
                "SignalR notification connection rejected because the user id claim is missing. ConnectionId={ConnectionId}, UserIdentifier={UserIdentifier}",
                Context.ConnectionId,
                Context.UserIdentifier);

            Context.Abort();
            return;
        }

        var groupName = GetGroupName(userId);

        await Groups.AddToGroupAsync(
            Context.ConnectionId,
            groupName,
            Context.ConnectionAborted);

        _logger.LogInformation(
            "SignalR notification connection established. UserId={UserId}, UserIdentifier={UserIdentifier}, Group={Group}, ConnectionId={ConnectionId}",
            userId,
            Context.UserIdentifier,
            groupName,
            Context.ConnectionId);

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var userId = GetCurrentUserIdText();

        if (!string.IsNullOrWhiteSpace(userId))
        {
            var groupName = GetGroupName(userId);

            try
            {
                await Groups.RemoveFromGroupAsync(
                    Context.ConnectionId,
                    groupName,
                    CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Failed to remove SignalR notification connection from group. UserId={UserId}, Group={Group}, ConnectionId={ConnectionId}",
                    userId,
                    groupName,
                    Context.ConnectionId);
            }
        }

        if (exception is not null)
        {
            _logger.LogWarning(
                exception,
                "SignalR notification connection closed with an error. ConnectionId={ConnectionId}",
                Context.ConnectionId);
        }

        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>
    /// Client may call: connection.invoke("MarkNotificationRead", notificationId)
    /// This updates the database and returns the updated unread count to the caller.
    /// </summary>
    public async Task MarkNotificationRead(Guid notificationId)
    {
        var userId = GetCurrentUserId();

        if (userId is null)
        {
            throw new HubException("Authentication is required.");
        }

        // The service broadcasts the new count to all of the user's connections (other tabs and devices too).
        await _notifications.MarkAsReadAsync(
            notificationId,
            userId.Value,
            Context.ConnectionAborted);
    }

    public static string GetGroupName(Guid userId)
    {
        return GetGroupName(userId.ToString("D"));
    }

    public static string GetGroupName(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            throw new ArgumentException("User id cannot be empty.", nameof(userId));
        }

        return $"user_{userId}";
    }

    private string? GetCurrentUserIdText()
    {
        return Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
    }

    private Guid? GetCurrentUserId()
    {
        var userIdText = GetCurrentUserIdText();

        return Guid.TryParse(userIdText, out var userId)
            ? userId
            : null;
    }
}
