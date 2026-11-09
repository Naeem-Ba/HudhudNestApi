using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Domain.Investments.Entities;

namespace HudhudNestApi.Application.Investments.Services;

/// <summary>
/// QA Phase 25, P25-D07: people who follow an investment project used to hear nothing when it posted an update.
/// Called after the update is committed; one notice per follower, never throws (a failed notice is logged and the
/// update stays saved). Capped per update so a project with a very large following cannot stall the request.
/// </summary>
public sealed class InvestmentWatcherNotifier
{
    public const int MaxWatchersPerUpdate = 1000;

    private readonly INotificationService _notifications;
    private readonly IInvestmentWatchlistRepository _watchlist;
    private readonly ILogger<InvestmentWatcherNotifier> _logger;

    public InvestmentWatcherNotifier(
        INotificationService notifications,
        IInvestmentWatchlistRepository watchlist,
        ILogger<InvestmentWatcherNotifier> logger)
    {
        _notifications = notifications;
        _watchlist = watchlist;
        _logger = logger;
    }

    public async Task NotifyAsync(InvestmentProject project, InvestmentUpdate update, CancellationToken ct)
    {
        try
        {
            var watcherIds = await _watchlist.ListWatcherIdsAsync(project.Id, MaxWatchersPerUpdate, ct);
            var dedupeKey = $"ipu:{update.Id:N}";

            foreach (var watcherId in watcherIds.Where(id => id != update.CreatedByUserId))
            {
                try
                {
                    await _notifications.NotifyInvestmentProjectUpdatedAsync(
                        watcherId, project.Id, project.Title, update.Title, dedupeKey, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex,
                        "Investment update notification failed. ProjectId={ProjectId}, WatcherId={WatcherId}",
                        project.Id, watcherId);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Could not notify followers of an investment update. ProjectId={ProjectId}", project.Id);
        }
    }
}
