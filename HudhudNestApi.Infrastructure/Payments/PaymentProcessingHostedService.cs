using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Payments;
using HudhudNestApi.Application.Payments.Services;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Payments;

/// <summary>
/// The payment engine's heartbeat. Everything here is a retry or a safety net — the customer-facing path (checkout,
/// webhook, settlement) never waits for it:
///   every minute  → deliver paid orders from the outbox, retry webhook events whose back-off elapsed;
///   every 5 min   → ask providers about orders that sat open too long, expire the abandoned ones, repair paid orders
///                   that somehow have neither a delivery nor an outbox message;
///   every 15 min  → charge due automatic renewals, move ended subscriptions to their final state.
///
/// Delivery and webhook retries always run (a switched-off system must still finish what was paid for). Provider calls
/// (reconciliation, renewals) run only while Payments:Enabled is true. One instance at a time, via an advisory lock.
/// </summary>
public sealed class PaymentProcessingHostedService : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);
    private const int ReconcileEveryTicks = 5;
    private const int RenewalsEveryTicks = 15;
    private const int BatchSize = 50;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptionsMonitor<PaymentOptions> _options;
    private readonly ILogger<PaymentProcessingHostedService> _logger;
    private int _ticks;

    public PaymentProcessingHostedService(
        IServiceScopeFactory scopeFactory, IOptionsMonitor<PaymentOptions> options, ILogger<PaymentProcessingHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Payment processing service started. Tick={Tick}.", Tick);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                _ticks++;
                await RunOnceAsync(_ticks, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Normal shutdown.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Payment processing cycle failed.");
            }

            await Task.Delay(Tick, stoppingToken);
        }
    }

    /// <summary>One cycle, internal so a test can drive it without the timer.</summary>
    internal async Task RunOnceAsync(int tick, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await BackgroundJobLock.TryRunAsync(
                db.Database.GetDbConnection(),
                BackgroundJobLockKeys.PaymentProcessing,
                nameof(PaymentProcessingHostedService),
                _logger,
                async () =>
                {
                    var lifecycle = scope.ServiceProvider.GetRequiredService<IPaymentLifecycleService>();
                    var webhooks = scope.ServiceProvider.GetRequiredService<IPaymentWebhookProcessor>();
                    var enabled = _options.CurrentValue.Enabled;

                    var outbox = await lifecycle.DrainOutboxAsync(BatchSize, ct);
                    var retried = await webhooks.RetryDueAsync(BatchSize, ct);

                    var reconciled = 0;
                    var repaired = 0;
                    var renewals = 0;
                    var finalized = 0;

                    if (tick % ReconcileEveryTicks == 0)
                    {
                        repaired = await lifecycle.RepairMissingOutboxAsync(BatchSize, ct);
                        if (enabled) reconciled = (await lifecycle.ReconcileOrdersAsync(BatchSize, ct)).Checked;
                    }

                    if (enabled && tick % RenewalsEveryTicks == 0)
                    {
                        renewals = (await lifecycle.ProcessRenewalsAsync(BatchSize, ct)).Processed;
                        finalized = (await lifecycle.FinalizeSubscriptionsAsync(BatchSize, ct)).Processed;
                    }

                    if (outbox.Processed + outbox.Failed + retried + reconciled + repaired + renewals + finalized > 0)
                    {
                        _logger.LogInformation(
                            "Payment processing cycle: delivered={Delivered}, deliveryFailed={DeliveryFailed}, webhooksRetried={Retried}, " +
                            "reconciled={Reconciled}, repaired={Repaired}, renewals={Renewals}, finalized={Finalized}.",
                            outbox.Processed, outbox.Failed, retried, reconciled, repaired, renewals, finalized);
                    }
                },
                ct);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
}
