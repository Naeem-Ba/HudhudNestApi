using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Leads;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Leads;

/// <summary>
/// Retries lead notices that were never stored (the first try failed or the instance stopped between commit and send).
/// The notice key is the assignment id, so a retry can never produce a second notice. Takes a Postgres advisory lock so two
/// instances never sweep at once.
/// </summary>
public sealed class LeadNotificationSweepHostedService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    private const int BatchSize = 100;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<LeadNotificationSweepHostedService> _logger;

    public LeadNotificationSweepHostedService(IServiceScopeFactory scopeFactory, ILogger<LeadNotificationSweepHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Lead notification sweep failed.");
            }

            await Task.Delay(Interval, stoppingToken);
        }
    }

    internal async Task<int> RunOnceAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var dispatcher = scope.ServiceProvider.GetRequiredService<LeadNotificationDispatcher>();
        var sent = 0;

        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await BackgroundJobLock.TryRunAsync(
                db.Database.GetDbConnection(),
                BackgroundJobLockKeys.LeadNotificationSweep,
                nameof(LeadNotificationSweepHostedService),
                _logger,
                async () => { sent = await dispatcher.SweepAsync(BatchSize, ct); },
                ct);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }

        if (sent > 0) _logger.LogInformation("Lead notification sweep sent {Count} notices.", sent);
        return sent;
    }
}
