using HudhudNestApi.Application.Listings.Currencies;
using HudhudNestApi.Domain.Marketing.Entities;

namespace HudhudNestApi.Application.Marketing.HomeCards;

public interface IHomeCardRepository
{
    Task<HomeCard?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>Not-deleted cards, newest first. <paramref name="includeArchived"/> false hides the archived ones.</summary>
    Task<IReadOnlyList<HomeCard>> ListAsync(bool includeArchived, CancellationToken ct = default);

    Task AddAsync(HomeCard card, CancellationToken ct = default);

    /// <summary>Published cards whose window contains <paramref name="utcNow"/>, with their translations.</summary>
    Task<IReadOnlyList<HomeCard>> GetLiveAsync(DateTime utcNow, CancellationToken ct = default);

    Task<IReadOnlyDictionary<Guid, HomeCardTotalsDto>> GetTotalsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default);

    Task<HomeCardStatsDto> GetStatsAsync(Guid id, DateOnly sinceDay, CancellationToken ct = default);

    /// <summary>Stores the event unless the same viewer already has one of this kind for this card today. True = it was new.</summary>
    Task<bool> TryRecordEventAsync(HomeCardEvent evt, CancellationToken ct = default);
}

/// <summary>Reads the listings the engine scores. Every query is bounded and ordered in the database (PostGIS), never in memory.</summary>
public interface IHomeCardCandidateReader
{
    /// <summary>The centre of the interest's area: the device point, else the catalogue place's own coordinates, else the middle of its listings. Null when nothing locates it.</summary>
    Task<(double Latitude, double Longitude)?> ResolveCenterAsync(HomeArea area, CancellationToken ct = default);

    /// <summary>The governorate a district or neighbourhood belongs to (a campaign aimed at a governorate must reach people browsing inside it).</summary>
    Task<int?> ResolveGovernorateAsync(HomeArea area, CancellationToken ct = default);

    /// <summary>On-market listings, nearest to <paramref name="center"/> first when it is given, newest first otherwise; at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<HomeCandidate>> ReadAsync(HomeInterest interest, (double Latitude, double Longitude)? center, int limit, CancellationToken ct = default);

    Task<CurrencyRates> LoadRatesAsync(CancellationToken ct = default);

    /// <summary>The home governorate the signed-in account itself chose, if any.</summary>
    Task<int?> GetHomeGovernorateAsync(Guid userId, CancellationToken ct = default);
}

/// <summary>Reuses the shared distributed cache (Redis when configured) without the Application layer knowing about it.</summary>
public interface IHomeCardsCache
{
    Task<T> GetOrCreateAsync<T>(string key, TimeSpan ttl, Func<CancellationToken, Task<T>> factory, CancellationToken ct = default);
}
