using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Security;
using HudhudNestApi.Infrastructure.Identity.Services;

namespace HudhudNestApi.Auth.Tests.Application.Security;

public sealed class CachedSecurityStampValidatorTests
{
    [Fact]
    [Trait("Category", "SecurityStampCache")]
    public async Task ValidateAsync_CacheMiss_FetchesFromReader_AndCachesSnapshot()
    {
        var userId = Guid.NewGuid();
        var cache = CreateCache();
        var reader = new CountingSecurityStampReader(
            new SecurityStampSnapshot("stamp-1", IsDeleted: false));

        var validator = CreateValidator(cache, reader);

        var first = await validator.ValidateAsync(userId, "stamp-1");
        var second = await validator.ValidateAsync(userId, "stamp-1");

        Assert.True(first.IsValid);
        Assert.True(second.IsValid);
        Assert.Equal(1, reader.CallCount);
    }

    [Fact]
    [Trait("Category", "SecurityStampCache")]
    public async Task ValidateAsync_CacheHit_DoesNotFetchFromReaderAgain()
    {
        var userId = Guid.NewGuid();
        var cache = CreateCache();
        var reader = new CountingSecurityStampReader(
            new SecurityStampSnapshot("db-stamp", IsDeleted: false));

        var validator = CreateValidator(cache, reader);

        var first = await validator.ValidateAsync(userId, "db-stamp");
        var second = await validator.ValidateAsync(userId, "db-stamp");

        Assert.True(first.IsValid);
        Assert.True(second.IsValid);
        Assert.Equal(1, reader.CallCount);
    }

    [Fact]
    [Trait("Category", "SecurityStampCache")]
    public async Task ValidateAsync_StampMismatch_ReturnsInvalid()
    {
        var userId = Guid.NewGuid();
        var cache = CreateCache();
        var reader = new CountingSecurityStampReader(
            new SecurityStampSnapshot("current-stamp", IsDeleted: false));

        var validator = CreateValidator(cache, reader);

        var result = await validator.ValidateAsync(userId, "old-stamp");

        Assert.False(result.IsValid);
        Assert.Equal("The token is no longer valid.", result.FailureMessage);
        Assert.Equal(1, reader.CallCount);
    }

    [Fact]
    [Trait("Category", "SecurityStampCache")]
    public async Task ValidateAsync_DeletedUser_ReturnsInvalid()
    {
        var userId = Guid.NewGuid();
        var cache = CreateCache();
        var reader = new CountingSecurityStampReader(
            new SecurityStampSnapshot("stamp-1", IsDeleted: true));

        var validator = CreateValidator(cache, reader);

        var result = await validator.ValidateAsync(userId, "stamp-1");

        Assert.False(result.IsValid);
        Assert.Equal("The user account is disabled.", result.FailureMessage);
    }

    [Fact]
    [Trait("Category", "SecurityStampCache")]
    public async Task ValidateAsync_BannedUser_ReturnsInvalid_EvenWithAMatchingStamp()
    {
        var userId = Guid.NewGuid();
        var cache = CreateCache();
        var reader = new CountingSecurityStampReader(
            new SecurityStampSnapshot("stamp-1", IsDeleted: false, IsBanned: true));

        var validator = CreateValidator(cache, reader);

        var result = await validator.ValidateAsync(userId, "stamp-1");

        Assert.False(result.IsValid);
        Assert.Equal("The user account is disabled.", result.FailureMessage);
    }

    [Fact]
    [Trait("Category", "SecurityStampCache")]
    public async Task ValidateAsync_UnknownUser_ReturnsInvalid_AndDoesNotCacheNull()
    {
        var userId = Guid.NewGuid();
        var cache = CreateCache();
        var reader = new CountingSecurityStampReader(null);

        var validator = CreateValidator(cache, reader);

        var first = await validator.ValidateAsync(userId, "stamp-1");
        var second = await validator.ValidateAsync(userId, "stamp-1");

        Assert.False(first.IsValid);
        Assert.False(second.IsValid);
        Assert.Equal(2, reader.CallCount);
    }

    private static IDistributedCache CreateCache()
    {
        return new MemoryDistributedCache(
            Options.Create(new MemoryDistributedCacheOptions()));
    }

    private static CachedSecurityStampValidator CreateValidator(
        IDistributedCache cache,
        IUserSecurityStampReader reader,
        HudhudNestApi.Infrastructure.Caching.CacheCircuitBreaker? circuit = null)
    {
        return new CachedSecurityStampValidator(
            cache,
            reader,
            NullLogger<CachedSecurityStampValidator>.Instance,
            circuit ?? new HudhudNestApi.Infrastructure.Caching.CacheCircuitBreaker());
    }

    /// <summary>A Redis that never answers: every call hangs until its token is cancelled.</summary>
    private sealed class HangingCache : IDistributedCache
    {
        public int Calls;
        public byte[]? Get(string key) => throw new NotSupportedException();
        public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
        {
            Interlocked.Increment(ref Calls);
            await Task.Delay(Timeout.Infinite, token);
            return null;
        }
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => throw new NotSupportedException();
        public async Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
        {
            Interlocked.Increment(ref Calls);
            await Task.Delay(Timeout.Infinite, token);
        }
        public void Refresh(string key) { }
        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;
        public void Remove(string key) { }
        public Task RemoveAsync(string key, CancellationToken token = default) => Task.CompletedTask;
    }

    [Fact]
    [Trait("Category", "SecurityStampCache")]
    public async Task ValidateAsync_RedisHangs_StaysFast_AndStopsCallingRedisOnceTheCircuitOpens()
    {
        // P25-D04: with Redis down each authenticated request used to wait two 5 s timeouts (11-12 s).
        var cache = new HangingCache();
        var reader = new CountingSecurityStampReader(new SecurityStampSnapshot("stamp-1", IsDeleted: false));
        var circuit = new HudhudNestApi.Infrastructure.Caching.CacheCircuitBreaker(operationTimeout: TimeSpan.FromMilliseconds(50));
        var validator = CreateValidator(cache, reader, circuit);
        var userId = Guid.NewGuid();

        var started = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 6; i++)
        {
            var result = await validator.ValidateAsync(userId, "stamp-1");
            Assert.True(result.IsValid); // the database answer is still authoritative
        }
        started.Stop();

        Assert.True(circuit.IsOpen);
        // Two failed reads (the writes are skipped once the circuit opens), then nothing: far fewer than 6 reads + 6 writes.
        Assert.True(cache.Calls <= 4, $"Redis was called {cache.Calls} times");
        Assert.True(started.ElapsedMilliseconds < 3000, $"took {started.ElapsedMilliseconds} ms");
        Assert.Equal(6, reader.CallCount);
    }

    private sealed class CountingSecurityStampReader : IUserSecurityStampReader
    {
        private readonly SecurityStampSnapshot? _snapshot;

        public CountingSecurityStampReader(SecurityStampSnapshot? snapshot)
        {
            _snapshot = snapshot;
        }

        public int CallCount { get; private set; }

        public Task<SecurityStampSnapshot?> GetSecurityStampAsync(
            Guid userId,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(_snapshot);
        }
    }
}
