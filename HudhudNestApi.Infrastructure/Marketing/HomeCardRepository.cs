using Microsoft.EntityFrameworkCore;
using Npgsql;
using HudhudNestApi.Application.Marketing.HomeCards;
using HudhudNestApi.Domain.Marketing.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Marketing;

public sealed class HomeCardRepository : IHomeCardRepository
{
    private readonly AppDbContext _db;

    public HomeCardRepository(AppDbContext db) => _db = db;

    // Soft-deleted cards are filtered here, in the one place that reads cards, instead of by a global filter (which would
    // also silently hide the translations and statistics of a card that still exists).
    private IQueryable<HomeCard> Cards => _db.HomeCards.Where(c => !c.IsDeleted);

    public Task<HomeCard?> GetAsync(Guid id, CancellationToken ct = default)
        => Cards.Include(c => c.Translations).FirstOrDefaultAsync(c => c.Id == id, ct);

    public async Task<IReadOnlyList<HomeCard>> ListAsync(bool includeArchived, CancellationToken ct = default)
        => await Cards.AsNoTracking().Include(c => c.Translations)
            .Where(c => includeArchived || c.Status != HomeCardStatus.Archived)
            .OrderByDescending(c => c.UpdatedAt)
            .ToListAsync(ct);

    public async Task AddAsync(HomeCard card, CancellationToken ct = default) => await _db.HomeCards.AddAsync(card, ct);

    public async Task<IReadOnlyList<HomeCard>> GetLiveAsync(DateTime utcNow, CancellationToken ct = default)
        => await Cards.AsNoTracking().Include(c => c.Translations)
            .Where(c => c.Status == HomeCardStatus.Published
                        && (c.StartsAtUtc == null || c.StartsAtUtc <= utcNow)
                        && (c.EndsAtUtc == null || c.EndsAtUtc > utcNow))
            .ToListAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, HomeCardTotalsDto>> GetTotalsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0)
            return new Dictionary<Guid, HomeCardTotalsDto>();

        var rows = await _db.HomeCardEvents.AsNoTracking()
            .Where(e => ids.Contains(e.HomeCardId))
            .GroupBy(e => e.HomeCardId)
            .Select(g => new
            {
                Id = g.Key,
                Impressions = g.LongCount(e => e.Kind == HomeCardEventKind.Impression),
                Clicks = g.LongCount(e => e.Kind == HomeCardEventKind.Click)
            })
            .ToListAsync(ct);

        return rows.ToDictionary(r => r.Id, r => new HomeCardTotalsDto(r.Impressions, r.Clicks, Ctr(r.Impressions, r.Clicks)));
    }

    public async Task<HomeCardStatsDto> GetStatsAsync(Guid id, DateOnly sinceDay, CancellationToken ct = default)
    {
        var events = _db.HomeCardEvents.AsNoTracking().Where(e => e.HomeCardId == id && e.Day >= sinceDay);

        var dailyRows = await events.GroupBy(e => e.Day)
            .Select(g => new
            {
                Day = g.Key,
                Impressions = g.LongCount(e => e.Kind == HomeCardEventKind.Impression),
                Clicks = g.LongCount(e => e.Kind == HomeCardEventKind.Click)
            })
            .ToListAsync(ct);
        var daily = dailyRows.OrderBy(r => r.Day).Select(r => new HomeCardDayRow(r.Day, r.Impressions, r.Clicks)).ToList();

        var byLanguage = await Breakdown(events, e => e.Language, ct, k => k);
        var byDevice = await Breakdown(events, e => e.Device, ct, k => k);
        var byGovernorate = await Breakdown(events, e => e.GovernorateId, ct, k => k?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown");

        long impressions = daily.Sum(d => d.Impressions), clicks = daily.Sum(d => d.Clicks);
        return new HomeCardStatsDto(id, new HomeCardTotalsDto(impressions, clicks, Ctr(impressions, clicks)), daily, byLanguage, byDevice, byGovernorate);
    }

    private static async Task<IReadOnlyList<HomeCardStatsRow>> Breakdown<TKey>(
        IQueryable<HomeCardEvent> events, System.Linq.Expressions.Expression<Func<HomeCardEvent, TKey>> key, CancellationToken ct, Func<TKey, string> label)
    {
        var rows = await events.GroupBy(key)
            .Select(g => new
            {
                Key = g.Key,
                Impressions = g.LongCount(e => e.Kind == HomeCardEventKind.Impression),
                Clicks = g.LongCount(e => e.Kind == HomeCardEventKind.Click)
            })
            .ToListAsync(ct);
        return rows
            .Select(r => new HomeCardStatsRow(label(r.Key), r.Impressions, r.Clicks, Ctr(r.Impressions, r.Clicks)))
            .OrderByDescending(r => r.Impressions).ThenBy(r => r.Key, StringComparer.Ordinal)
            .ToList();
    }

    private static double Ctr(long impressions, long clicks) => impressions <= 0 ? 0d : Math.Round((double)clicks / impressions, 4);

    public async Task<bool> TryRecordEventAsync(HomeCardEvent evt, CancellationToken ct = default)
    {
        // One statement; the unique index decides, so two simultaneous calls (a double-tap, two tabs) can never both count.
        const string sql = """
            INSERT INTO "HomeCardEvents" ("Id", "HomeCardId", "Kind", "ViewerHash", "Day", "OccurredAt", "Language", "Device", "GovernorateId")
            VALUES (@id, @card, @kind, @hash, @day, @at, @lang, @device, @gov)
            ON CONFLICT ("HomeCardId", "Kind", "ViewerHash", "Day") DO NOTHING
            """;

        var inserted = await _db.Database.ExecuteSqlRawAsync(sql,
            new object[]
            {
                new NpgsqlParameter("id", evt.Id),
                new NpgsqlParameter("card", evt.HomeCardId),
                new NpgsqlParameter("kind", evt.Kind.ToString()),
                new NpgsqlParameter("hash", evt.ViewerHash),
                new NpgsqlParameter("day", evt.Day),
                new NpgsqlParameter("at", DateTime.SpecifyKind(evt.OccurredAt, DateTimeKind.Unspecified)),
                new NpgsqlParameter("lang", evt.Language),
                new NpgsqlParameter("device", evt.Device),
                new NpgsqlParameter("gov", (object?)evt.GovernorateId ?? DBNull.Value)
            }, ct);

        return inserted > 0;
    }
}
