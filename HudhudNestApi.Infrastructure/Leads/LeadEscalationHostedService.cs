using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Leads;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Leads;

/// <summary>
/// Runs <see cref="LeadEscalationService"/> every few minutes. A Postgres advisory lock makes one instance the only one working
/// at a time; the service itself is idempotent per request (every stage is stored on the request), so a restart in the middle of a
/// pass, a second instance after the lock was released, or a pass that is repeated changes nothing that was already done.
/// Never logs a name, phone or e-mail: ids and counts only.
/// </summary>
public sealed class LeadEscalationHostedService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptions<LeadOptions> _options;
    private readonly ILogger<LeadEscalationHostedService> _logger;

    public LeadEscalationHostedService(IServiceScopeFactory scopeFactory, IOptions<LeadOptions> options, ILogger<LeadEscalationHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Value.EscalationJobEnabled)
        {
            _logger.LogInformation("Lead escalation job is switched off (Leads:EscalationJobEnabled=false).");
            return;
        }

        // A short pause at start so a deploy that restarts several instances does not make them all scan at the same instant.
        await Task.Delay(TimeSpan.FromSeconds(Random.Shared.Next(5, 30)), stoppingToken);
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
                _logger.LogError(ex, "Lead escalation pass failed.");
            }

            await Task.Delay(Interval, stoppingToken);
        }
    }

    internal async Task<LeadEscalationRunResult?> RunOnceAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<LeadEscalationService>();
        LeadEscalationRunResult? result = null;

        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await BackgroundJobLock.TryRunAsync(
                db.Database.GetDbConnection(),
                BackgroundJobLockKeys.LeadEscalation,
                nameof(LeadEscalationHostedService),
                _logger,
                async () => { result = await service.RunBatchAsync(ct); },
                ct);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }

        if (result is { Examined: > 0 })
            _logger.LogInformation(
                "Lead escalation pass: examined {Examined}, escalated {Escalated}, unhandled {Unhandled}, overdue {Overdue}, customer notices {Notices}, failed {Failed}.",
                result.Examined, result.Escalated, result.FlaggedUnhandled, result.FlaggedOverdue, result.CustomerNotices, result.Failed);
        return result;
    }
}
