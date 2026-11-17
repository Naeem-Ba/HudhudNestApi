using Microsoft.EntityFrameworkCore;
using Npgsql;
using HudhudNestApi.Application.Ai;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Ai;

public sealed class AiUsageStore : IAiUsageStore
{
    private readonly AppDbContext _db;

    public AiUsageStore(AppDbContext db) => _db = db;

    public async Task<int?> TryIncrementAsync(string subjectKey, DateOnly day, int limit, CancellationToken ct = default)
    {
        if (limit <= 0)
            return null;

        // One statement: two concurrent requests of the same subject can never both pass the limit. At the limit the
        // conditional update touches no row, RETURNING yields nothing, and nothing is counted.
        const string sql = """
            INSERT INTO "AiUsageDays" ("SubjectKey", "Day", "Messages")
            VALUES (@subject, @day, 1)
            ON CONFLICT ("SubjectKey", "Day")
            DO UPDATE SET "Messages" = "AiUsageDays"."Messages" + 1
            WHERE "AiUsageDays"."Messages" < @limit
            RETURNING "Messages" AS "Value"
            """;

        var rows = await _db.Database.SqlQueryRaw<int>(sql,
                new NpgsqlParameter("subject", subjectKey),
                new NpgsqlParameter("day", day),
                new NpgsqlParameter("limit", limit))
            .ToListAsync(ct);
        return rows.Count == 0 ? null : rows[0];
    }

    public async Task<int> CountAsync(string subjectKey, DateOnly from, DateOnly to, CancellationToken ct = default)
        => await _db.AiUsageDays.AsNoTracking()
            .Where(u => u.SubjectKey == subjectKey && u.Day >= from && u.Day <= to)
            .SumAsync(u => (int?)u.Messages, ct) ?? 0;

    public Task<int> DeleteOlderThanAsync(DateOnly day, CancellationToken ct = default)
        => _db.AiUsageDays.Where(u => u.Day < day).ExecuteDeleteAsync(ct);
}
