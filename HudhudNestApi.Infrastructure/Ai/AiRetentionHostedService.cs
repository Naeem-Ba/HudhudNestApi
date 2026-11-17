using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Ai;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Ai;

/// <summary>
/// Deletes conversations whose retention ended (<c>HudhudAi:ConversationRetentionDays</c>, pushed forward by each
/// message) and usage counters older than <c>HudhudAi:UsageRetentionDays</c>. Runs even while the assistant is
/// switched off, so stored data still ages out. Postgres advisory lock: one instance sweeps at a time.
/// </summary>
public sealed class AiRetentionHostedService : BackgroundService
{
    private static readonly TimeSpan SweepInterval = TimeSpan.FromHours(6);
    private const int BatchSize = 500;
    private const int MaxBatchesPerSweep = 20;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AiRetentionHostedService> _logger;

    public AiRetentionHostedService(IServiceScopeFactory scopeFactory, ILogger<AiRetentionHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(12), stoppingToken); }
        catch (OperationCanceledException) { return; }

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
                _logger.LogError(ex, "Hudhud AI retention sweep failed.");
            }

            try { await Task.Delay(SweepInterval, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    internal async Task<int> RunOnceAsync(CancellationToken ct, DateTime? utcNow = null)
    {
        var now = utcNow ?? DateTime.UtcNow;
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var conversations = scope.ServiceProvider.GetRequiredService<IAiConversationRepository>();
        var usage = scope.ServiceProvider.GetRequiredService<IAiUsageStore>();
        var options = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<HudhudAiOptions>>().CurrentValue;

        var removed = 0;
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await BackgroundJobLock.TryRunAsync(
                db.Database.GetDbConnection(),
                BackgroundJobLockKeys.AiRetention,
                nameof(AiRetentionHostedService),
                _logger,
                async () =>
                {
                    for (var i = 0; i < MaxBatchesPerSweep; i++)
                    {
                        var n = await conversations.DeleteExpiredAsync(now, BatchSize, ct);
                        removed += n;
                        if (n < BatchSize)
                            break;
                    }

                    var keepDays = Math.Max(35, options.UsageRetentionDays);
                    removed += await usage.DeleteOlderThanAsync(DateOnly.FromDateTime(now.AddDays(-keepDays)), ct);
                },
                ct);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }

        if (removed > 0)
            _logger.LogInformation("Hudhud AI retention removed {Count} rows.", removed);

        return removed;
    }
}
