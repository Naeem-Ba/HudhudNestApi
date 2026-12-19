using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Notifications.Push;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Notifications.Push;

public sealed class PushNotificationDispatcher : IPushNotificationDispatcher
{
    private readonly AppDbContext _db;
    private readonly IPushSender _sender;
    private readonly ILogger<PushNotificationDispatcher> _logger;

    public PushNotificationDispatcher(
        AppDbContext db,
        IPushSender sender,
        ILogger<PushNotificationDispatcher> logger)
    {
        _db = db;
        _sender = sender;
        _logger = logger;
    }

    public async Task DispatchAsync(Guid recipientId, PushPayload payload, CancellationToken ct = default)
    {
        try
        {
            // The recipient must still have a live sign-in somewhere. After the last session ended (sign-out, expiry,
            // revocation, superseded) a token still bound to the account would keep ringing on a phone that left it.
            // A device that signed out while another of the account's devices stays signed in is handled at sign-out,
            // where the device unbinds itself.
            var now = DateTime.UtcNow;
            var hasLiveSession = await _db.RefreshTokens
                .IgnoreQueryFilters()
                .AsNoTracking()
                .AnyAsync(t => t.UserId == recipientId && !t.IsRevoked && t.ExpiresAt > now, ct);
            if (!hasLiveSession)
            {
                _logger.LogInformation(
                    "Push skipped, recipient has no live session. RecipientId={RecipientId}, NotificationId={NotificationId}",
                    recipientId, payload.NotificationId);
                return;
            }

            var tokens = await _db.DeviceTokens
                .AsNoTracking()
                .Where(t => t.UserId == recipientId)
                .Select(t => new { t.Id, t.Token })
                .ToListAsync(ct);

            if (tokens.Count == 0)
            {
                return;
            }

            var dead = new List<Guid>();
            foreach (var t in tokens)
            {
                PushSendStatus status;
                try
                {
                    status = await _sender.SendAsync(t.Token, payload, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // One device's failure (a crash, a timeout of its own call) says nothing about the account's
                    // other devices and nothing about this token: keep the row, tell the log, go on. Never the token.
                    _logger.LogWarning(ex,
                        "Push to one device failed, the account's other devices are still tried. RecipientId={RecipientId}, NotificationId={NotificationId}, Device={DeviceFingerprint}",
                        recipientId, payload.NotificationId, PushTokenFingerprint.Of(t.Token));
                    continue;
                }

                if (status == PushSendStatus.InvalidToken)
                {
                    dead.Add(t.Id);
                }
                else if (status == PushSendStatus.Disabled)
                {
                    return; // not configured: no point trying the rest
                }
            }

            if (dead.Count > 0)
            {
                await _db.DeviceTokens.Where(t => dead.Contains(t.Id)).ExecuteDeleteAsync(ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Never the notification text: it names people and listings.
            _logger.LogWarning(ex, "Push dispatch failed. RecipientId={RecipientId}, NotificationId={NotificationId}",
                recipientId, payload.NotificationId);
        }
    }
}
