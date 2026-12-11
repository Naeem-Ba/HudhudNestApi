using HudhudNestApi.Application.Growth;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Application.Referrals;
using HudhudNestApi.Domain.Growth.Entities;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Referrals.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HudhudNestApi.Infrastructure.Referrals;

/// <summary>
/// Growth engine P5: decides pending referrals from real activity, once an hour, under an advisory lock.
/// Qualified when the invited account (1) still exists and is not banned, (2) has a confirmed phone when
/// required, (3) has a listing on the market for at least N days. Rejected when it shares the referrer's phone
/// number or when either account is gone or banned. Expired after the window. Nothing here grants a reward.
///
/// P2-02: the sweep no longer reads "the oldest 500 pending rows" (which starved newer referrals behind a pile of
/// idle ones). It works in three stages, each paging through only the rows it can act on: (1) accounts that
/// went inactive, (2) rows that are READY (phone and listing conditions already hold, found by a database
/// query), (3) rows past the window. Idle rows are never loaded except to expire them.
/// P2-03: a ready referral whose referrer already has the maximum qualified in 30 days is NOT rejected: it stays
/// Pending with the reason "waiting_referrer_cap" and qualifies in a later sweep when a place frees up (or
/// expires with the window). The cap is counted in the same single-worker pass, so it cannot be exceeded.
/// </summary>
public sealed class ReferralQualificationHostedService : BackgroundService
{
    internal static readonly TimeSpan Interval = TimeSpan.FromHours(1);
    internal const int BatchSize = 200;
    internal const int MaxBatchesPerStage = 25;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ReferralQualificationHostedService> _logger;

    public ReferralQualificationHostedService(IServiceScopeFactory scopeFactory, ILogger<ReferralQualificationHostedService> logger)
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
                await RunOnceAsync(DateTime.UtcNow, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Normal shutdown.
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Referral qualification sweep failed.");
            }

            await Task.Delay(Interval, stoppingToken);
        }
    }

    internal sealed record SweepResult(int Qualified, int Rejected, int Expired, int Waiting = 0);

    internal async Task<SweepResult> RunOnceAsync(DateTime nowUtc, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var options = scope.ServiceProvider.GetRequiredService<IOptions<ReferralOptions>>().Value;
        var notifications = scope.ServiceProvider.GetRequiredService<INotificationService>();
        var growth = scope.ServiceProvider.GetRequiredService<IGrowthEventRecorder>();
        var result = new SweepResult(0, 0, 0);
        if (!options.Enabled)
            return result;

        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await BackgroundJobLock.TryRunAsync(
                db.Database.GetDbConnection(),
                BackgroundJobLockKeys.ReferralQualification,
                nameof(ReferralQualificationHostedService),
                _logger,
                async () => result = await SweepAsync(db, options, notifications, growth, _logger, nowUtc, ct),
                ct);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }

        return result;
    }

    private static async Task<SweepResult> SweepAsync(
        AppDbContext db, ReferralOptions options, INotificationService notifications, IGrowthEventRecorder growth,
        ILogger logger, DateTime nowUtc, CancellationToken ct)
    {
        int qualified = 0, rejected = 0, expired = 0, waiting = 0;

        // ---- Stage 1: an account on either side went away or was banned -> rejected -------------------
        for (var batch = 0; batch < MaxBatchesPerStage; batch++)
        {
            var rows = await db.Referrals
                .Where(r => r.Status == ReferralStatus.Pending)
                .Where(r =>
                    !db.Users.Any(u => u.Id == r.ReferredUserId && !u.IsDeleted && !u.IsBanned) ||
                    !db.Users.Any(u => u.Id == r.ReferrerUserId && !u.IsDeleted && !u.IsBanned))
                .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
                .Take(BatchSize)
                .ToListAsync(ct);
            if (rows.Count == 0)
                break;

            var ids = rows.SelectMany(r => new[] { r.ReferrerUserId, r.ReferredUserId }).Distinct().ToList();
            var live = (await db.Users.AsNoTracking()
                    .Where(u => ids.Contains(u.Id) && !u.IsDeleted && !u.IsBanned)
                    .Select(u => u.Id).ToListAsync(ct)).ToHashSet();
            foreach (var r in rows)
            {
                var reason = !live.Contains(r.ReferredUserId) ? "invited_account_inactive" : "referrer_inactive";
                r.Reject(reason, nowUtc);
                rejected++;
            }
            await db.SaveChangesAsync(ct);
            foreach (var r in rows)
                ReferralTelemetry.Rejected(logger, r.Id, r.ReferrerUserId, r.ReferredUserId, r.Reason ?? "rejected");
            db.ChangeTracker.Clear();
        }

        // ---- Stage 2: ready referrals -> qualified, or kept waiting when the referrer is at the cap -------
        var listedBefore = nowUtc.AddDays(-Math.Max(0, options.QualifyingListingDays));
        // No AsNoTracking here: inside a composed query it would switch tracking off for the whole query,
        // and the referral rows loaded below must stay tracked to be saved.
        var ownersWithListing = db.Properties
            .Where(Property.OnMarket(nowUtc))
            .Where(p => p.PublishedAt != null && p.PublishedAt <= listedBefore)
            .Select(p => p.OwnerId)
            .Distinct();

        var capSince = nowUtc.AddDays(-30);
        var cap = options.MaxQualifiedPerReferrerPer30Days;
        var qualifiedRecently = (await db.Referrals.AsNoTracking()
                .Where(r => r.Status == ReferralStatus.Qualified && r.DecidedAt >= capSince)
                .GroupBy(r => r.ReferrerUserId)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToListAsync(ct))
            .ToDictionary(x => x.Key, x => x.Count);
        var atCap = qualifiedRecently.Where(kv => kv.Value >= cap).Select(kv => kv.Key).ToList();

        DateTime? lastCreated = null;
        Guid lastId = Guid.Empty;
        var waitingByReferrer = new Dictionary<Guid, int>();
        for (var batch = 0; batch < MaxBatchesPerStage; batch++)
        {
            var query = db.Referrals
                .Where(r => r.Status == ReferralStatus.Pending)
                .Where(r => !options.RequireConfirmedPhone || db.Users.Any(u => u.Id == r.ReferredUserId && u.PhoneNumberConfirmed))
                .Where(r => ownersWithListing.Contains(r.ReferredUserId))
                // A referrer already at the cap whose row is already marked waiting is not read again until a place frees up.
                .Where(r => !(r.Reason == Referral.WaitingForCapReason && atCap.Contains(r.ReferrerUserId)));
            if (lastCreated is not null)
            {
                var c = lastCreated.Value; var i = lastId;
                query = query.Where(r => r.CreatedAt > c || (r.CreatedAt == c && r.Id.CompareTo(i) > 0));
            }
            var rows = await query.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).Take(BatchSize).ToListAsync(ct);
            if (rows.Count == 0)
                break;
            lastCreated = rows[^1].CreatedAt;
            lastId = rows[^1].Id;

            var ids = rows.SelectMany(r => new[] { r.ReferrerUserId, r.ReferredUserId }).Distinct().ToList();
            var users = await db.Users.AsNoTracking()
                .Where(u => ids.Contains(u.Id))
                .Select(u => new { u.Id, u.PhoneNumberLookupHash })
                .ToDictionaryAsync(u => u.Id, ct);

            var newlyQualified = new List<Referral>();
            var rejectedNow = new List<Referral>();
            foreach (var r in rows)
            {
                users.TryGetValue(r.ReferredUserId, out var referred);
                users.TryGetValue(r.ReferrerUserId, out var referrer);

                // The same phone number on both accounts: one person inviting themselves. The unique index on the
                // lookup hash already stops two accounts holding it at once, so this is a guard in case that index changes.
                if (referred?.PhoneNumberLookupHash is not null && referred.PhoneNumberLookupHash == referrer?.PhoneNumberLookupHash)
                {
                    r.Reject("same_phone", nowUtc);
                    rejectedNow.Add(r);
                    rejected++;
                    continue;
                }

                var count = qualifiedRecently.GetValueOrDefault(r.ReferrerUserId);
                if (count >= cap)
                {
                    if (r.Reason != Referral.WaitingForCapReason)
                    {
                        r.MarkWaitingForCap();
                        waitingByReferrer[r.ReferrerUserId] = waitingByReferrer.GetValueOrDefault(r.ReferrerUserId) + 1;
                        waiting++;
                    }
                    continue;
                }

                r.Qualify(nowUtc);
                qualifiedRecently[r.ReferrerUserId] = count + 1;
                newlyQualified.Add(r);
                qualified++;
            }

            await db.SaveChangesAsync(ct);

            // After the save: a failed notification must not undo a decision.
            foreach (var r in rejectedNow)
                ReferralTelemetry.Rejected(logger, r.Id, r.ReferrerUserId, r.ReferredUserId, r.Reason ?? "rejected");
            foreach (var r in newlyQualified)
            {
                ReferralTelemetry.Qualified(logger, r.Id, r.ReferrerUserId, r.ReferredUserId);
                await notifications.NotifyReferralQualifiedAsync(r.ReferrerUserId, r.Id, ct);
                await growth.RecordAsync(GrowthEventNames.ReferralQualified, $"referral_qualified:{r.Id:N}",
                    r.ReferrerUserId, subjectId: r.Id, ct: ct);
            }
            db.ChangeTracker.Clear();
        }
        foreach (var (referrerId, n) in waitingByReferrer)
            ReferralTelemetry.WaitingForCap(logger, referrerId, n);

        // ---- Stage 3: past the window and still pending (idle, or waiting for the cap) -> expired --------
        var expireBefore = nowUtc.AddDays(-options.WindowDays);
        for (var batch = 0; batch < MaxBatchesPerStage; batch++)
        {
            var rows = await db.Referrals
                .Where(r => r.Status == ReferralStatus.Pending && r.CreatedAt <= expireBefore)
                .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
                .Take(BatchSize)
                .ToListAsync(ct);
            if (rows.Count == 0)
                break;
            foreach (var r in rows)
            {
                r.Expire(nowUtc);
                expired++;
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }

        return new SweepResult(qualified, rejected, expired, waiting);
    }
}
