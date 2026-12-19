using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Notifications.Push;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Notifications.Push;

public sealed class PushNotificationDispatcher : IPushNotificationDispatcher
{
    private readonly AppDbContext _db;
    private readonly IPushSender _sender;
    private readonly ILogger<PushNotificationDispatcher> _logger;
    private readonly TimeSpan _budget;

    public PushNotificationDispatcher(
        AppDbContext db,
        IPushSender sender,
        ILogger<PushNotificationDispatcher> logger,
        IOptions<PushOptions> options)
    {
        _db = db;
        _sender = sender;
        _logger = logger;
        _budget = TimeSpan.FromSeconds(Math.Clamp(options.Value.DispatchBudgetSeconds, 1, 120));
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

            // One budget for ALL devices of this notification: they are tried one after the other (never in parallel), so
            // several slow devices could otherwise hold the caller for devices x per-call timeout. Three different ends:
            //   - the CALLER cancelled (ct): stop and let the cancellation go up, as before;
            //   - the BUDGET ran out: stop trying, leave every row alone (running out of time says nothing about a token);
            //   - ONE DEVICE failed (exception or a non-Sent answer): log, keep its row, go on with the next.
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(_budget);

            var dead = new List<Guid>();
            var tried = 0;
            foreach (var t in tokens)
            {
                if (budget.IsCancellationRequested)
                {
                    break;
                }

                PushSendStatus status;
                try
                {
                    tried++;
                    // WaitAsync makes the budget bind even a sender that ignores its cancellation token.
                    status = await _sender.SendAsync(t.Token, payload, budget.Token).WaitAsync(budget.Token);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException) when (budget.IsCancellationRequested)
                {
                    break; // the budget ran out while this device was being tried: no verdict about its token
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

            if (budget.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                _logger.LogWarning(
                    "Push budget of {BudgetSeconds}s used up; the devices not answered in time were not deleted. RecipientId={RecipientId}, NotificationId={NotificationId}, Devices={Devices}, Tried={Tried}",
                    _budget.TotalSeconds, recipientId, payload.NotificationId, tokens.Count, tried);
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
