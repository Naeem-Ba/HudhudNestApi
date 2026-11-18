using Microsoft.Extensions.Options;
using Moq;
using HudhudNestApi.Application.Ai;

namespace HudhudNestApi.Application.Tests.Ai;

public sealed class AiQuotaTests
{
    private sealed class MemoryUsage : IAiUsageStore
    {
        public readonly Dictionary<(string, DateOnly), int> Rows = new();
        public Task<int?> TryIncrementAsync(string subjectKey, DateOnly day, int limit, CancellationToken ct = default)
        {
            var current = Rows.GetValueOrDefault((subjectKey, day));
            if (current >= limit) return Task.FromResult<int?>(null);
            Rows[(subjectKey, day)] = current + 1;
            return Task.FromResult<int?>(current + 1);
        }
        public Task<int> CountAsync(string subjectKey, DateOnly from, DateOnly to, CancellationToken ct = default)
            => Task.FromResult(Rows.Where(r => r.Key.Item1 == subjectKey && r.Key.Item2 >= from && r.Key.Item2 <= to).Sum(r => r.Value));
        public Task<int> DeleteOlderThanAsync(DateOnly day, CancellationToken ct = default) => Task.FromResult(0);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static (AiQuota Quota, MemoryUsage Usage, FixedClock Clock) Create(HudhudAiOptions? options = null)
    {
        var monitor = new Mock<IOptionsMonitor<HudhudAiOptions>>();
        monitor.Setup(m => m.CurrentValue).Returns(options ?? new HudhudAiOptions { GuestMessagesPerDay = 2, UserMessagesPerDay = 3, UserMessagesPerMonth = 4 });
        var usage = new MemoryUsage();
        var clock = new FixedClock(new DateTimeOffset(2026, 11, 17, 10, 0, 0, TimeSpan.Zero));
        return (new AiQuota(usage, monitor.Object, clock), usage, clock);
    }

    [Fact]
    public async Task Guest_daily_limit()
    {
        var (quota, _, _) = Create();
        var key = quota.GuestKey("1.2.3.4|ua");
        Assert.Equal(AiRefusal.None, (await quota.TryConsumeAsync(key, true, default)).Refusal);
        var second = await quota.TryConsumeAsync(key, true, default);
        Assert.Equal(AiRefusal.None, second.Refusal);
        Assert.Equal(0, second.Usage.RemainingToday);
        Assert.Null(second.Usage.RemainingThisMonth);
        Assert.Equal(AiRefusal.QuotaDaily, (await quota.TryConsumeAsync(key, true, default)).Refusal);
    }

    [Fact]
    public async Task User_monthly_limit_is_checked_before_counting()
    {
        var (quota, usage, clock) = Create();
        var key = AiQuota.UserKey(Guid.NewGuid());
        for (var i = 0; i < 3; i++) Assert.Equal(AiRefusal.None, (await quota.TryConsumeAsync(key, false, default)).Refusal);
        Assert.Equal(AiRefusal.QuotaDaily, (await quota.TryConsumeAsync(key, false, default)).Refusal);

        clock.Now = clock.Now.AddDays(1);
        Assert.Equal(AiRefusal.None, (await quota.TryConsumeAsync(key, false, default)).Refusal);   // 4th counted this month
        var refused = await quota.TryConsumeAsync(key, false, default);
        Assert.Equal(AiRefusal.QuotaMonthly, refused.Refusal);
        Assert.Equal(0, refused.Usage.RemainingThisMonth);
        Assert.Equal(1, usage.Rows[(key, DateOnly.FromDateTime(clock.Now.UtcDateTime))]);       // the refusal did not count
    }

    [Fact]
    public async Task Peek_does_not_count()
    {
        var (quota, usage, _) = Create();
        var key = AiQuota.UserKey(Guid.NewGuid());
        var peek = await quota.PeekAsync(key, false, default);
        Assert.Equal(3, peek.RemainingToday);
        Assert.Equal(4, peek.RemainingThisMonth);
        Assert.Empty(usage.Rows);
        Assert.Equal(new DateTime(2026, 11, 18, 0, 0, 0, DateTimeKind.Utc), peek.ResetsAtUtc);
    }

    [Fact]
    public void Guest_key_is_a_keyed_hash_never_the_address()
    {
        var (quota, _, _) = Create(new HudhudAiOptions { GuestHashKey = "test-key" });
        var key = quota.GuestKey("10.0.0.1|Mozilla");
        Assert.StartsWith("g:", key);
        Assert.DoesNotContain("10.0.0.1", key);
        Assert.Equal(42, key.Length);
        Assert.Equal(key, quota.GuestKey("10.0.0.1|Mozilla"));
        Assert.NotEqual(key, quota.GuestKey("10.0.0.2|Mozilla"));
    }
}
