using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace HudhudNestApi.Application.Ai;

/// <summary>
/// Fair-use limits of the free assistant, justified by capacity, never sold. Counters live in PostgreSQL
/// (<see cref="IAiUsageStore"/>), not in Redis, so the assistant does not spend the Redis plan's command quota and
/// keeps working when Redis is down.
/// </summary>
public sealed class AiQuota
{
    private static readonly byte[] ProcessKey = RandomNumberGenerator.GetBytes(32);

    private readonly IAiUsageStore _usage;
    private readonly IOptionsMonitor<HudhudAiOptions> _options;
    private readonly TimeProvider _clock;

    public AiQuota(IAiUsageStore usage, IOptionsMonitor<HudhudAiOptions> options, TimeProvider clock)
    {
        _usage = usage;
        _options = options;
        _clock = clock;
    }

    public static string UserKey(Guid userAccountId) => "u:" + userAccountId.ToString("N");

    /// <summary>A guest's key: a keyed hash of what identifies the client; the raw address is not stored.</summary>
    public string GuestKey(string? fingerprint)
    {
        var configured = _options.CurrentValue.GuestHashKey;
        var key = string.IsNullOrWhiteSpace(configured) ? ProcessKey : Encoding.UTF8.GetBytes(configured);
        var hash = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(fingerprint ?? string.Empty));
        return "g:" + Convert.ToHexString(hash, 0, 20).ToLowerInvariant();
    }

    /// <summary>Counts one message if it is within the limits; otherwise refuses without counting anything.</summary>
    public async Task<(AiRefusal Refusal, AiUsageDto Usage)> TryConsumeAsync(string subjectKey, bool isGuest, CancellationToken ct)
    {
        var options = _options.CurrentValue;
        var now = _clock.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(now);
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var dailyLimit = Math.Max(0, isGuest ? options.GuestMessagesPerDay : options.UserMessagesPerDay);
        int? monthlyLimit = isGuest ? null : Math.Max(0, options.UserMessagesPerMonth);

        int? usedMonth = null;
        if (monthlyLimit is { } limit)
        {
            usedMonth = await _usage.CountAsync(subjectKey, monthStart, today, ct);
            if (usedMonth >= limit)
                return (AiRefusal.QuotaMonthly, Build(now, dailyLimit, null, monthlyLimit, usedMonth));
        }

        // A refused attempt is never counted, so hitting the daily limit does not eat into the month.
        var usedToday = dailyLimit <= 0 ? null : await _usage.TryIncrementAsync(subjectKey, today, dailyLimit, ct);
        if (usedToday is null)
            return (AiRefusal.QuotaDaily, Build(now, dailyLimit, dailyLimit, monthlyLimit, usedMonth));

        return (AiRefusal.None, Build(now, dailyLimit, usedToday, monthlyLimit, usedMonth + 1));
    }

    public async Task<AiUsageDto> PeekAsync(string subjectKey, bool isGuest, CancellationToken ct)
    {
        var options = _options.CurrentValue;
        var now = _clock.GetUtcNow().UtcDateTime;
        var today = DateOnly.FromDateTime(now);
        var dailyLimit = isGuest ? options.GuestMessagesPerDay : options.UserMessagesPerDay;
        int? monthlyLimit = isGuest ? null : options.UserMessagesPerMonth;
        var usedToday = await _usage.CountAsync(subjectKey, today, today, ct);
        int? usedMonth = isGuest ? null : await _usage.CountAsync(subjectKey, new DateOnly(today.Year, today.Month, 1), today, ct);
        return Build(now, dailyLimit, usedToday, monthlyLimit, usedMonth);
    }

    private static AiUsageDto Build(DateTime now, int dailyLimit, int? usedToday, int? monthlyLimit, int? usedMonth)
    {
        var tomorrow = now.Date.AddDays(1);
        return new AiUsageDto(
            usedToday is null ? null : Math.Max(0, dailyLimit - usedToday.Value),
            monthlyLimit is null || usedMonth is null ? null : Math.Max(0, monthlyLimit.Value - usedMonth.Value),
            DateTime.SpecifyKind(tomorrow, DateTimeKind.Utc));
    }
}
