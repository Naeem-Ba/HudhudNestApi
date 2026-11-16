using Microsoft.EntityFrameworkCore;
using Npgsql;
using HudhudNestApi.Application.Agencies.Analytics;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Agencies;

public sealed class AgencyAnalyticsRepository : IAgencyAnalyticsRepository
{
    private readonly AppDbContext _db;

    public AgencyAnalyticsRepository(AppDbContext db) => _db = db;

    public Task<AgencyAnalyticsTarget?> GetTargetAsync(Guid agencyId, CancellationToken ct = default)
        => _db.Agencies.AsNoTracking()
            .Where(a => a.Id == agencyId)
            .Select(a => new AgencyAnalyticsTarget(a.Id, a.Slug, a.OwnerUserId, a.IsActive))
            .FirstOrDefaultAsync(ct);

    public Task<AgencyAnalyticsTarget?> GetTargetByQrCodeAsync(string code, CancellationToken ct = default)
        => _db.Agencies.AsNoTracking()
            .Where(a => a.QrCode == code)
            .Select(a => new AgencyAnalyticsTarget(a.Id, a.Slug, a.OwnerUserId, a.IsActive))
            .FirstOrDefaultAsync(ct);

    public Task<Guid?> GetUserAgencyIdAsync(Guid userId, CancellationToken ct = default)
        => _db.UserAccounts.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => u.AgencyId)
            .FirstOrDefaultAsync(ct);

    public async Task<bool> TryRecordAsync(
        Guid agencyId, AgencyProfileEventType type, AgencyEventChannel channel, AgencyEventSource source,
        string viewerKeyHash, long bucket, DateTime nowUtc, CancellationToken ct = default)
    {
        // One statement: the ledger insert and the day's total commit together, and the total only grows
        // when the insert really inserted (no conflict on the dedupe key).
        const string sql = """
            WITH ins AS (
                INSERT INTO "AgencyProfileEvents" ("Id", "AgencyId", "Type", "Channel", "Source", "ViewerKeyHash", "Bucket", "OccurredAt")
                VALUES (@id, @agency, @type, @channel, @source, @hash, @bucket, @now)
                ON CONFLICT ("AgencyId", "Type", "Channel", "ViewerKeyHash", "Bucket") DO NOTHING
                RETURNING 1)
            INSERT INTO "AgencyProfileDailyStats" ("AgencyId", "Day", "Type", "Channel", "Source", "Count")
            SELECT @agency, @day, @type, @channel, @source, 1 WHERE EXISTS (SELECT 1 FROM ins)
            ON CONFLICT ("AgencyId", "Day", "Type", "Channel", "Source")
            DO UPDATE SET "Count" = "AgencyProfileDailyStats"."Count" + 1
            RETURNING "Count" AS "Value"
            """;

        var updated = await _db.Database.SqlQueryRaw<int>(sql,
                new NpgsqlParameter("id", Guid.NewGuid()),
                new NpgsqlParameter("agency", agencyId),
                new NpgsqlParameter("type", type.ToString()),
                new NpgsqlParameter("channel", channel.ToString()),
                new NpgsqlParameter("source", source.ToString()),
                new NpgsqlParameter("hash", viewerKeyHash),
                new NpgsqlParameter("bucket", bucket),
                new NpgsqlParameter("now", DateTime.SpecifyKind(nowUtc, DateTimeKind.Unspecified)),
                new NpgsqlParameter("day", DateOnly.FromDateTime(nowUtc)))
            .ToListAsync(ct);

        return updated.Count > 0;
    }

    public async Task<bool> TryAssignQrCodeAsync(Guid agencyId, string code, DateTime nowUtc, CancellationToken ct = default)
    {
        try
        {
            // Only when none is set yet: a code that was printed must never be replaced.
            var now = DateTime.SpecifyKind(nowUtc, DateTimeKind.Unspecified);
            var changed = await _db.Database.ExecuteSqlAsync($"""
                UPDATE "Agencies" SET "QrCode" = {code}, "UpdatedAt" = {now}
                WHERE "Id" = {agencyId} AND "QrCode" IS NULL
                """, ct);
            return changed > 0;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return false;
        }
    }

    public Task<string?> GetQrCodeAsync(Guid agencyId, CancellationToken ct = default)
        => _db.Agencies.AsNoTracking()
            .Where(a => a.Id == agencyId)
            .Select(a => a.QrCode)
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<AgencyDailyStatRow>> GetDailyStatsAsync(
        Guid agencyId, DateOnly from, DateOnly to, CancellationToken ct = default)
        => await _db.AgencyProfileDailyStats.AsNoTracking()
            .Where(s => s.AgencyId == agencyId && s.Day >= from && s.Day <= to)
            .Select(s => new AgencyDailyStatRow(s.Day, s.Type, s.Channel, s.Source, s.Count))
            .ToListAsync(ct);

    public Task<int> CountUniqueVisitorsAsync(Guid agencyId, DateTime fromUtc, CancellationToken ct = default)
    {
        var from = DateTime.SpecifyKind(fromUtc, DateTimeKind.Unspecified);
        return _db.AgencyProfileEvents.AsNoTracking()
            .Where(e => e.AgencyId == agencyId && e.OccurredAt >= from)
            .Select(e => e.ViewerKeyHash)
            .Distinct()
            .CountAsync(ct);
    }

    public Task<int> PurgeOlderThanAsync(DateTime cutoffUtc, int batchSize, CancellationToken ct = default)
    {
        var cutoff = DateTime.SpecifyKind(cutoffUtc, DateTimeKind.Unspecified);
        return _db.Database.ExecuteSqlAsync($"""
            DELETE FROM "AgencyProfileEvents"
            WHERE "Id" IN (SELECT "Id" FROM "AgencyProfileEvents" WHERE "OccurredAt" < {cutoff} LIMIT {batchSize})
            """, ct);
    }
}
