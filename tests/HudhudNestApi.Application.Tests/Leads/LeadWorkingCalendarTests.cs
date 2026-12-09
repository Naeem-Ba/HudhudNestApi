using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Leads;

namespace HudhudNestApi.Application.Tests.Leads;

/// <summary>
/// Working days for the response target: Sunday to Thursday in Asia/Damascus, no holiday calendar, zone data instead of a
/// fixed offset, and a fallback when the host has no zone data.
/// </summary>
public sealed class LeadWorkingCalendarTests
{
    private static LeadWorkingCalendar Calendar(Action<LeadOptions>? tweak = null)
    {
        var o = new LeadOptions();
        tweak?.Invoke(o);
        return new LeadWorkingCalendar(Options.Create(o));
    }

    private static DateTime Utc(int y, int m, int d, int h = 0, int min = 0) => new(y, m, d, h, min, 0, DateTimeKind.Utc);

    [Fact]
    public void ThursdayRequest_ReachesOneWorkingDayOnSunday_AtTheSameLocalTime()
    {
        // 2026-12-10 is a Thursday. 09:00 UTC is 12:00 in Damascus.
        Assert.Equal(DayOfWeek.Thursday, Utc(2026, 12, 10).DayOfWeek);
        var due = Calendar().AddWorkingDays(Utc(2026, 12, 10, 9), 1);
        Assert.Equal(Utc(2026, 12, 13, 9), due);            // Sunday
        Assert.Equal(DayOfWeek.Sunday, due.DayOfWeek);
    }

    [Fact]
    public void FiveWorkingDaysFromSunday_IsTheFollowingSunday()
    {
        var due = Calendar().AddWorkingDays(Utc(2026, 12, 6, 9), 5);   // Sunday -> Mon Tue Wed Thu Sun
        Assert.Equal(Utc(2026, 12, 13, 9), due);
    }

    [Fact]
    public void ThreeWorkingDaysFromSunday_IsWednesday()
        => Assert.Equal(Utc(2026, 12, 9, 9), Calendar().AddWorkingDays(Utc(2026, 12, 6, 9), 3));

    [Theory]
    [InlineData(11)]    // Friday
    [InlineData(12)]    // Saturday
    public void RequestSentOnTheWeekend_CountsFromTheNextWorkingDate(int day)
    {
        var due = Calendar().AddWorkingDays(Utc(2026, 12, day, 9), 1);
        Assert.Equal(Utc(2026, 12, 13, 9), due);            // the first working date after the start is Sunday
    }

    [Fact]
    public void LocalDate_DecidesTheDay_NotTheUtcDate()
    {
        // 22:30 UTC on Thursday is 01:30 on Friday in Damascus (UTC+3): the request was sent on the local Friday.
        // The next working date is Sunday; Sunday 01:30 in Damascus is Saturday 22:30 UTC.
        var due = Calendar().AddWorkingDays(Utc(2026, 12, 10, 22, 30), 1);
        Assert.Equal(Utc(2026, 12, 12, 22, 30), due);
    }

    [Fact]
    public void ZeroOrNegative_ReturnsTheStart()
        => Assert.Equal(Utc(2026, 12, 6, 9), Calendar().AddWorkingDays(Utc(2026, 12, 6, 9), 0));

    [Fact]
    public void WorkingDaysBetween_CountsOnlyFullWorkingDays()
    {
        var c = Calendar();
        var start = Utc(2026, 12, 6, 9);                                  // Sunday
        Assert.Equal(0, c.WorkingDaysBetween(start, Utc(2026, 12, 7, 8)));
        Assert.Equal(1, c.WorkingDaysBetween(start, Utc(2026, 12, 7, 9)));
        Assert.Equal(4, c.WorkingDaysBetween(start, Utc(2026, 12, 12, 9)));   // Saturday: Mon..Thu done, weekend adds nothing
        Assert.Equal(5, c.WorkingDaysBetween(start, Utc(2026, 12, 13, 9)));
    }

    [Fact]
    public void WorkingDays_AreConfigurable()
    {
        var c = Calendar(o => o.WorkingDays = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday]);
        Assert.Equal(Utc(2026, 12, 11, 9), c.AddWorkingDays(Utc(2026, 12, 10, 9), 1));   // Friday now counts
    }

    [Fact]
    public void UnknownZone_FallsBackToTheFixedOffset_WithoutFailing()
    {
        var c = Calendar(o => { o.TimeZoneId = "Not/AZone"; o.FallbackUtcOffsetHours = 3; });
        Assert.Equal(Utc(2026, 12, 12, 22, 30), c.AddWorkingDays(Utc(2026, 12, 10, 22, 30), 1));
    }

    [Fact]
    public void ZoneData_IsUsed_NotAFixedOffset()
    {
        // A zone with daylight saving shows the offset really comes from the zone database.
        var c = Calendar(o => o.TimeZoneId = "Europe/Berlin");
        // 23:30 UTC on Thursday in winter is 00:30 on Friday in Berlin (UTC+1); in summer it is 01:30 (UTC+2).
        // The next working date is Sunday 00:30 local: Saturday 23:30 UTC in winter (UTC+1), Saturday 22:30 UTC in summer (UTC+2).
        Assert.Equal(Utc(2026, 12, 12, 23, 30), c.AddWorkingDays(Utc(2026, 12, 10, 23, 30), 1));
        Assert.Equal(Utc(2026, 7, 4, 22, 30), c.AddWorkingDays(Utc(2026, 7, 2, 22, 30), 1));
    }
}

public sealed class LeadOptionsValidatorTests
{
    private static readonly LeadOptionsValidator Validator = new();

    [Fact]
    public void Defaults_AreValid() => Assert.True(Validator.Validate(null, new LeadOptions()).Succeeded);

    [Theory]
    [InlineData(nameof(LeadOptions.EscalateAfterHours), 0)]
    [InlineData(nameof(LeadOptions.UnhandledAfterWorkingDays), 0)]
    [InlineData(nameof(LeadOptions.ResponseTargetWorkingDays), 100)]
    [InlineData(nameof(LeadOptions.MaxEscalationRounds), -1)]
    [InlineData(nameof(LeadOptions.MaxOfficesPerLeadTotal), 0)]
    [InlineData(nameof(LeadOptions.GracePeriodDays), 0)]
    [InlineData(nameof(LeadOptions.EscalationBatchSize), 0)]
    [InlineData(nameof(LeadOptions.MaxNotifyRecipientsPerOffice), 0)]
    public void OutOfRangeValue_IsRefused(string property, int value)
    {
        var o = new LeadOptions();
        typeof(LeadOptions).GetProperty(property)!.SetValue(o, value);
        var result = Validator.Validate(null, o);
        Assert.True(result.Failed);
        Assert.Contains(property, result.FailureMessage);
    }

    [Fact]
    public void TotalOfficesBelowFirstRound_IsRefused()
        => Assert.True(Validator.Validate(null, new LeadOptions { MaxOfficesPerLead = 5, MaxOfficesPerLeadTotal = 3 }).Failed);

    [Fact]
    public void TargetBeforeTheUnhandledThreshold_IsRefused()
        => Assert.True(Validator.Validate(null, new LeadOptions { UnhandledAfterWorkingDays = 4, ResponseTargetWorkingDays = 3 }).Failed);

    [Fact]
    public void NoWorkingDays_IsRefused()
        => Assert.True(Validator.Validate(null, new LeadOptions { WorkingDays = [] }).Failed);
}
