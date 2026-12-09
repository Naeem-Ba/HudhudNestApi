using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HudhudNestApi.Application.Leads;

/// <summary>
/// Counts working days for the response target. A day counts when its calendar date, in the configured zone
/// (<see cref="LeadOptions.TimeZoneId"/>, Asia/Damascus by default), is one of <see cref="LeadOptions.WorkingDays"/> (Sunday to
/// Thursday by default). There is no holiday calendar in version 1: an official holiday counts as a working day.
///
/// "N working days after T" is the same local time of day on the Nth working date after T's date; weekend dates are skipped.
/// A request sent on Thursday evening therefore reaches "1 working day" on Sunday at the same time. The zone comes from the zone
/// database, never from a fixed offset, so a change of Syria's offset needs only updated zone data.
/// </summary>
public sealed class LeadWorkingCalendar
{
    private readonly TimeZoneInfo _zone;
    private readonly HashSet<DayOfWeek> _days;

    public LeadWorkingCalendar(IOptions<LeadOptions> options, ILogger<LeadWorkingCalendar>? logger = null)
    {
        var o = options.Value;
        _days = [.. o.WorkingDays];
        try
        {
            _zone = TimeZoneInfo.FindSystemTimeZoneById(o.TimeZoneId);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            logger?.LogWarning(
                "Time zone {Zone} is not available on this host; working days use a fixed UTC{Offset:+0;-0} offset instead.",
                o.TimeZoneId, o.FallbackUtcOffsetHours);
            _zone = TimeZoneInfo.CreateCustomTimeZone("lead-fallback", TimeSpan.FromHours(o.FallbackUtcOffsetHours), "lead-fallback", "lead-fallback");
        }
    }

    public TimeZoneInfo Zone => _zone;

    public bool IsWorkingDay(DateTime utc) => _days.Contains(ToLocal(utc).DayOfWeek);

    /// <summary>The instant, in UTC, at which <paramref name="workingDays"/> working days have passed since <paramref name="startUtc"/>.</summary>
    public DateTime AddWorkingDays(DateTime startUtc, int workingDays)
    {
        if (workingDays <= 0) return Utc(startUtc);
        var local = ToLocal(startUtc);
        var date = local.Date;
        var counted = 0;
        while (counted < workingDays)
        {
            date = date.AddDays(1);
            if (_days.Contains(date.DayOfWeek)) counted++;
        }

        var target = date + local.TimeOfDay;
        // A local time that does not exist (the hour skipped by a clock change) moves forward to the first valid instant.
        if (_zone.IsInvalidTime(target)) target = target.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(target, DateTimeKind.Unspecified), _zone);
    }

    /// <summary>Whole working days that have fully passed between the two instants (0 when <paramref name="toUtc"/> is not later).</summary>
    public int WorkingDaysBetween(DateTime fromUtc, DateTime toUtc)
    {
        if (toUtc <= fromUtc) return 0;
        var count = 0;
        while (AddWorkingDays(fromUtc, count + 1) <= toUtc && count < 3650) count++;
        return count;
    }

    private DateTime ToLocal(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(Utc(utc), _zone);

    private static DateTime Utc(DateTime value) => value.Kind == DateTimeKind.Utc ? value : DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
