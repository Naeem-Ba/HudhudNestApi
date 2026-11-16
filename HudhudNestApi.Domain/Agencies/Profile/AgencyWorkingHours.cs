using System.Globalization;

namespace HudhudNestApi.Domain.Agencies.Profile;

/// <summary>One opening period, "HH:mm" to "HH:mm" in the office's local time. "24:00" closes at midnight.</summary>
public sealed record AgencyTimeRange(string Opens, string Closes);

/// <summary>One day of the week. No ranges means closed that day.</summary>
public sealed record AgencyWorkingDay(DayOfWeek Day, IReadOnlyList<AgencyTimeRange> Ranges);

/// <summary>
/// Weekly opening hours (offices directory P4). Either not given at all, or all seven days, each closed or
/// open for one or two periods (a split day such as 9-14 and 17-20). Periods do not cross midnight.
/// </summary>
public static class AgencyWorkingHours
{
    public const int MaxRangesPerDay = 2;

    /// <summary>Null when valid; otherwise a short reason in Arabic for the error response.</summary>
    public static string? Validate(IReadOnlyList<AgencyWorkingDay>? days)
    {
        if (days is null) return null;
        if (days.Count != 7 || days.Any(d => d is null) || days.Select(d => d.Day).Distinct().Count() != 7)
            return "ساعات العمل يجب أن تشمل أيام الأسبوع السبعة مرة واحدة لكل يوم.";

        foreach (var day in days)
        {
            if (!Enum.IsDefined(day.Day)) return "يوم غير صالح.";
            var ranges = day.Ranges ?? [];
            if (ranges.Count > MaxRangesPerDay) return "فترتان على الأكثر في اليوم.";

            var previousClose = -1;
            foreach (var range in ranges)
            {
                if (range is null || !TryMinutes(range.Opens, allowMidnightEnd: false, out var opens)
                    || !TryMinutes(range.Closes, allowMidnightEnd: true, out var closes))
                    return "الوقت يجب أن يكون بصيغة HH:mm.";
                if (opens >= closes) return "وقت الإغلاق يجب أن يكون بعد وقت الفتح.";
                if (opens < previousClose) return "الفترات يجب أن تكون مرتبة ولا تتداخل.";
                previousClose = closes;
            }
        }

        return null;
    }

    /// <summary>The days in a fixed order (Saturday first, as offices in the region list them).</summary>
    public static IReadOnlyList<AgencyWorkingDay> Ordered(IReadOnlyList<AgencyWorkingDay> days)
        => days.OrderBy(d => ((int)d.Day + 1) % 7)
            .Select(d => d with { Ranges = (d.Ranges ?? []).ToList() })
            .ToList();

    private static bool TryMinutes(string? value, bool allowMidnightEnd, out int minutes)
    {
        minutes = 0;
        if (value is not { Length: 5 } || value[2] != ':') return false;
        if (allowMidnightEnd && value == "24:00")
        {
            minutes = 24 * 60;
            return true;
        }
        if (!TimeOnly.TryParseExact(value, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            return false;
        minutes = time.Hour * 60 + time.Minute;
        return true;
    }
}
