using Microsoft.Extensions.Caching.Distributed;
using HudhudNestApi.Application.Marketing.HomeCards;
using HudhudNestApi.Infrastructure.Caching;

namespace HudhudNestApi.Infrastructure.Marketing;

/// <summary>The shared distributed cache (Redis when configured, memory otherwise) behind the Application's tiny cache port.</summary>
public sealed class HomeCardsCache : IHomeCardsCache
{
    private readonly IDistributedCache _cache;

    public HomeCardsCache(IDistributedCache cache) => _cache = cache;

    public Task<T> GetOrCreateAsync<T>(string key, TimeSpan ttl, Func<CancellationToken, Task<T>> factory, CancellationToken ct = default)
        => _cache.GetOrCreateAsync(key, ttl, factory, ct);
}
