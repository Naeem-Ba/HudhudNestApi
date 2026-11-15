using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Application.Search.Interfaces;
using HudhudNestApi.Domain.Search.Entities;
using HudhudNestApi.Domain.Search.Enums;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Repositories;

namespace HudhudNestApi.Infrastructure.Search;

/// <summary>
/// Phase-0, Task 3 — periodically re-runs every SavedSearch's filter against
/// newly published properties and notifies the owner about fresh matches.
///
/// Reuses PropertyRepository.ApplyFilter (the exact same filter-building logic
/// GetPagedAsync uses for manual search) instead of re-implementing matching
/// rules here — a saved search alert must never disagree with what a live search
/// for the same criteria would return.
///
/// Pattern mirrors the other recurring hosted services (e.g. PhoneVerificationHostedService):
/// IServiceScopeFactory + a polling loop, because DbContext/scoped services cannot be
/// injected directly into a singleton BackgroundService.
/// </summary>
public sealed class SavedSearchMatchHostedService : BackgroundService
{
    private static readonly TimeSpan MatchInterval = TimeSpan.FromMinutes(15);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<SavedSearchMatchHostedService> _logger;

    public SavedSearchMatchHostedService(
        IServiceScopeFactory scopeFactory,
        ILogger<SavedSearchMatchHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("Saved search match service started. Interval: {Interval}.", MatchInterval);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Normal shutdown.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Saved search matching run failed.");
            }

            await Task.Delay(MatchInterval, stoppingToken);
        }
    }

    /// <summary>
    /// Guarded by a Postgres advisory lock (BackgroundJobLockKeys.SavedSearchMatch): every
    /// deployed instance runs this same timer against the same saved searches, and without
    /// coordination two instances would notify the same owner of the same match twice. See
    /// B-6 in RELEASE-BLOCKERS-AR.md.
    /// </summary>
    private const int MaxMatchesPerSearchPerRun = 10;

    /// <summary>P18-D04: saved searches are processed in batches of this size (bounded memory and tracker).</summary>
    internal const int SearchBatchSize = 200;

    internal Task RunOnceAsync(CancellationToken ct) => RunOnceAsync(DateTime.UtcNow, ct);

    internal async Task RunOnceAsync(DateTime nowUtc, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var savedSearches = scope.ServiceProvider.GetRequiredService<ISavedSearchRepository>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var notifications = scope.ServiceProvider.GetRequiredService<INotificationService>();

        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await BackgroundJobLock.TryRunAsync(
                db.Database.GetDbConnection(),
                BackgroundJobLockKeys.SavedSearchMatch,
                nameof(SavedSearchMatchHostedService),
                _logger,
                async () =>
                {
                    var now = nowUtc;
                    var matchedCount = 0;
                    var searchCount = 0;

                    // One read of the rate table per sweep, shared by every search that prices in a currency.
                    var rates = await PropertyRepository.LoadCurrencyRatesAsync(db, ct);

                    // P18-D04: the sweep used to load every saved search at once and keep them all tracked.
                    // Now it walks them in Id-ordered batches, saves each batch and drops it from the tracker.
                    Guid? afterId = null;
                    while (true)
                    {
                        var batch = await savedSearches.GetBatchAsync(afterId, SearchBatchSize, ct);
                        if (batch.Count == 0)
                            break;
                        afterId = batch[^1].Id;
                        searchCount += batch.Count;

                        foreach (var savedSearch in batch)
                        {
                            // Growth engine P3: paused searches are skipped; a daily search waits 24 hours after
                            // its last summary (its cursor stays put, so nothing published meanwhile is lost).
                            if (savedSearch.IsPaused || !savedSearch.IsDigestDue(now))
                                continue;

                            // First run for a search only looks forward from its creation — never
                            // floods the owner with every pre-existing listing that already matched.
                            var since = savedSearch.LastMatchedAt ?? savedSearch.CreatedAt;

                            var filter = ToFilterDto(savedSearch);
                            var query = PropertyRepository.ApplyFilter(db.Properties.AsNoTracking(), filter,
                                await PropertyRepository.ResolveLocationFallbackAsync(db, filter, ct), rates)
                                // Growth engine P1 (G3.1): the moment a listing went public, not when its draft
                                // was created. A draft created before the cursor and published later used to be
                                // skipped forever. ApplyFilter already limits this to listings on the market.
                                .Where(p => (p.PublishedAt ?? p.CreatedAt) > since);

                            if (savedSearch.Frequency == SavedSearchFrequency.Daily)
                            {
                                var newest = await query
                                    .OrderByDescending(p => p.PublishedAt ?? p.CreatedAt)
                                    .Select(p => (DateTime?)(p.PublishedAt ?? p.CreatedAt))
                                    .FirstOrDefaultAsync(ct);
                                if (newest is null)
                                    continue;

                                var count = await query.CountAsync(ct);
                                await notifications.NotifySavedSearchDigestAsync(
                                    savedSearch.UserId, savedSearch.Id, savedSearch.Name, count, now, ct);
                                savedSearch.MarkMatchedUpTo(newest.Value);
                                savedSearch.RecordDelivery(count, now);
                                matchedCount += count;
                                continue;
                            }

                            var matches = await query
                                // Oldest first: when more than the cap match, the rest are picked up by the next
                                // sweep (the cursor below only advances past what was actually handled).
                                .OrderBy(p => p.PublishedAt ?? p.CreatedAt)
                                .ThenBy(p => p.Id)
                                .Take(MaxMatchesPerSearchPerRun) // Cap per run — an unusually broad saved search should not spam the user.
                                .ToListAsync(ct);

                            if (matches.Count == 0)
                                continue;

                            foreach (var property in matches)
                            {
                                await notifications.NotifySavedSearchMatchAsync(
                                    savedSearch.UserId,
                                    property.Id,
                                    property.Title,
                                    // Empty falls back to the recipient's own language ("saved search"); a fixed
                                    // Arabic fallback reached English and German users (growth engine P3).
                                    savedSearch.Name ?? string.Empty,
                                    ct);
                            }

                            // savedSearch came from ISavedSearchRepository.GetBatchAsync(), which
                            // returns tracked entities specifically so this mutation is picked up
                            // by the single SaveChangesAsync call below — no explicit Update()
                            // call needed.
                            savedSearch.MarkMatchedUpTo(matches[^1].PublishedAt ?? matches[^1].CreatedAt);
                            savedSearch.RecordDelivery(matches.Count, now);
                            matchedCount += matches.Count;
                        }

                        await db.SaveChangesAsync(ct);
                        db.ChangeTracker.Clear();

                        if (batch.Count < SearchBatchSize)
                            break;
                    }

                    if (matchedCount > 0)
                    {
                        _logger.LogInformation("Saved search run notified {Count} new matches across {SearchCount} searches.", matchedCount, searchCount);
                    }
                },
                ct);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static PropertyFilterDto ToFilterDto(SavedSearch s) => new()
    {
        Page = 1,
        PageSize = 10,
        CountryCode = s.CountryCode,
        City = s.City,
        Region = s.Region,
        GovernorateId = s.GovernorateId,
        DistrictId = s.DistrictId,
        NeighborhoodId = s.NeighborhoodId,
        PropertyTypeId = s.PropertyTypeId,
        ListingType = s.ListingType,
        MinPrice = s.MinPrice,
        MaxPrice = s.MaxPrice,
        CurrencyCode = s.CurrencyCode,
        MinRooms = s.MinRooms,
        MaxRooms = s.MaxRooms,
        MinArea = s.MinArea,
        MaxArea = s.MaxArea,
        HasBalcony = s.HasBalcony,
        HasElevator = s.HasElevator,
        HasParkingSpace = s.HasParkingSpace,
        FloorFrom = s.FloorFrom,
        FloorTo = s.FloorTo,
    };
}
