using HudhudNestApi.Application.Referrals;
using HudhudNestApi.Domain.Referrals.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HudhudNestApi.Infrastructure.Referrals;

public sealed class ReferralStore : IReferralStore
{
    private readonly AppDbContext _db;
    private readonly ReferralOptions _options;
    private readonly ILogger<ReferralStore> _logger;

    /// <summary>An account counts as "new" for this long after it was created (covers the in-transaction call and its immediate retry).</summary>
    internal static readonly TimeSpan NewAccountMaxAge = TimeSpan.FromMinutes(15);

    public ReferralStore(AppDbContext db, IOptions<ReferralOptions> options, ILogger<ReferralStore> logger)
    {
        _db = db;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<ReferralCode> GetOrCreateCodeAsync(Guid userId, DateTime nowUtc, CancellationToken ct)
    {
        var existing = await _db.ReferralCodes.AsNoTracking().FirstOrDefaultAsync(c => c.UserId == userId, ct);
        if (existing is not null)
            return existing;

        // A collision on 31^8 codes is very unlikely; retry a few times, and a concurrent first request of the
        // same user is resolved by the primary key (the loser reads the winner's code).
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var code = ReferralCode.Generate(userId, nowUtc);
            var inserted = await _db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO "ReferralCodes" ("UserId", "Code", "CreatedAt")
                VALUES ({code.UserId}, {code.Code}, {code.CreatedAt})
                ON CONFLICT DO NOTHING
                """, ct);
            var row = await _db.ReferralCodes.AsNoTracking().FirstOrDefaultAsync(c => c.UserId == userId, ct);
            if (row is not null)
                return row;
            if (inserted == 0)
                continue; // the code itself collided with another user's
        }

        throw new InvalidOperationException("Could not create a referral code.");
    }

    public async Task<ReferralAttachOutcome> AttachAtRegistrationAsync(Guid newUserId, string? code, DateTime nowUtc,
        CancellationToken ct, ReferralAttachContext? context = null)
    {
        var method = context?.Method ?? "unknown";
        var correlation = ReferralTelemetry.Correlation(context?.JourneyId);
        var retry = context?.Retry ?? false;
        var normalized = ReferralCode.Normalize(code);
        try
        {
            if (string.IsNullOrWhiteSpace(code))
                return ReferralAttachOutcome.NoCode; // nothing was sent: not an event worth a log line

            if (!_options.Enabled)
                return Skip(newUserId, ReferralAttachOutcome.Disabled, normalized, method, correlation);
            if (normalized is null)
                return Skip(newUserId, ReferralAttachOutcome.InvalidCode, null, method, correlation);

            ReferralTelemetry.AttachAttempted(_logger, newUserId, normalized, method, correlation, retry);

            var owner = await _db.ReferralCodes.AsNoTracking()
                .Where(c => c.Code == normalized)
                .Select(c => (Guid?)c.UserId)
                .FirstOrDefaultAsync(ct);
            if (owner is null)
                return Skip(newUserId, ReferralAttachOutcome.UnknownCode, normalized, method, correlation);
            if (owner == newUserId)
                return Skip(newUserId, ReferralAttachOutcome.SelfReferral, normalized, method, correlation);

            // Only a brand-new account can be tied to a referrer: a sign-in to an old account, or any later call, must not.
            var createdAt = await _db.UserAccounts.AsNoTracking()
                .Where(a => a.Id == newUserId).Select(a => (DateTime?)a.CreatedAt).FirstOrDefaultAsync(ct);
            if (createdAt is null || createdAt.Value < nowUtc - NewAccountMaxAge || createdAt.Value > nowUtc + TimeSpan.FromMinutes(5))
                return Skip(newUserId, ReferralAttachOutcome.NotNewAccount, normalized, method, correlation);

            var referral = Referral.Create(owner.Value, newUserId, normalized, nowUtc);

            // Inside the sign-up transaction the insert shares it; a savepoint keeps a failing insert from
            // poisoning the account that is being created.
            var tx = _db.Database.CurrentTransaction;
            const string savepoint = "referral_attach";
            if (tx is not null)
                await tx.CreateSavepointAsync(savepoint, ct);
            try
            {
                var inserted = await _db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO "Referrals" ("Id", "ReferrerUserId", "ReferredUserId", "Code", "Status", "CreatedAt")
                    VALUES ({referral.Id}, {referral.ReferrerUserId}, {referral.ReferredUserId}, {referral.Code}, {(int)referral.Status}, {referral.CreatedAt})
                    ON CONFLICT ("ReferredUserId") DO NOTHING
                    """, ct);
                if (tx is not null)
                    await tx.ReleaseSavepointAsync(savepoint, ct);

                if (inserted == 0)
                    return Skip(newUserId, ReferralAttachOutcome.AlreadyReferred, normalized, method, correlation);

                ReferralTelemetry.Created(_logger, referral.Id, referral.ReferrerUserId, newUserId, normalized, method, correlation);
                return ReferralAttachOutcome.Attached;
            }
            catch
            {
                if (tx is not null)
                {
                    try { await tx.RollbackToSavepointAsync(savepoint, CancellationToken.None); }
                    catch { /* the transaction is unusable; the caller's commit will surface it */ }
                }
                throw;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ReferralTelemetry.Failed(_logger, ex, newUserId, normalized, method, correlation, retry);
            return ReferralAttachOutcome.Failed;
        }
    }

    private ReferralAttachOutcome Skip(Guid userId, ReferralAttachOutcome outcome, string? code, string method, string correlation)
    {
        ReferralTelemetry.Skipped(_logger, userId, outcome, code, method, correlation);
        return outcome;
    }

    public async Task<ReferralStatusCounts> GetStatusCountsAsync(Guid referrerUserId, CancellationToken ct)
    {
        var grouped = await _db.Referrals.AsNoTracking()
            .Where(r => r.ReferrerUserId == referrerUserId)
            .GroupBy(r => r.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        int Of(ReferralStatus s) => grouped.Where(g => g.Status == s).Select(g => g.Count).FirstOrDefault();
        return new ReferralStatusCounts(Of(ReferralStatus.Pending), Of(ReferralStatus.Qualified), Of(ReferralStatus.Rejected), Of(ReferralStatus.Expired));
    }

    public async Task<IReadOnlyList<Referral>> GetByReferrerPageAsync(Guid referrerUserId, int page, int pageSize, CancellationToken ct) =>
        await _db.Referrals.AsNoTracking()
            .Where(r => r.ReferrerUserId == referrerUserId)
            .OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id)
            .Skip((Math.Max(1, page) - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

    public async Task<AdminReferralPage> GetAdminPageAsync(ReferralStatus? status, int page, int pageSize, CancellationToken ct)
    {
        var query = _db.Referrals.AsNoTracking();
        if (status.HasValue)
            query = query.Where(r => r.Status == status.Value);

        var total = await query.CountAsync(ct);
        var items = await query
            .OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(r => new AdminReferralDto(
                r.Id,
                r.ReferrerUserId,
                _db.UserAccounts.Where(u => u.Id == r.ReferrerUserId).Select(u => u.FirstName + " " + u.LastName).FirstOrDefault() ?? "",
                r.ReferredUserId,
                _db.UserAccounts.Where(u => u.Id == r.ReferredUserId).Select(u => u.FirstName + " " + u.LastName).FirstOrDefault() ?? "",
                r.Code,
                r.Status.ToString(),
                r.Reason,
                r.CreatedAt,
                r.DecidedAt,
                r.RewardedAt))
            .ToListAsync(ct);
        return new AdminReferralPage(items, total);
    }

    public async Task<bool> TryMarkRewardedAsync(Guid id, Guid adminUserId, DateTime nowUtc, CancellationToken ct) =>
        await _db.Referrals
            .Where(r => r.Id == id && r.Status == ReferralStatus.Qualified && r.RewardedAt == null)
            .ExecuteUpdateAsync(set => set
                .SetProperty(r => r.RewardedAt, nowUtc)
                .SetProperty(r => r.RewardedByUserId, adminUserId), ct) == 1;

    public Task<Referral?> GetAsync(Guid id, CancellationToken ct) => _db.Referrals.FirstOrDefaultAsync(r => r.Id == id, ct);

    public Task SaveAsync(CancellationToken ct) => _db.SaveChangesAsync(ct);
}
