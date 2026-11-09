using HudhudNestApi.Application.ShortStay.Commands.CreateBooking;
using HudhudNestApi.Domain.ShortStay;

namespace HudhudNestApi.Application.Tests.ShortStay.Commands;

/// <summary>QA Phase 26, P26-D04: booking date window, infants ceiling and the Syrian "today".</summary>
public sealed class CreateBookingCommandValidatorTests
{
    private static readonly CreateBookingCommandValidator Validator = new();
    private static DateOnly Local => ShortStayBookingPolicy.LocalToday();

    private static CreateBookingCommand Make(DateOnly checkIn, DateOnly checkOut, int infants = 0)
        => new(Guid.NewGuid(), Guid.NewGuid(), checkIn, checkOut, 2, 0, infants, "PayOnArrival", true);

    [Fact]
    public void AStayStartingTodayInSyria_IsAccepted()
        => Assert.True(Validator.Validate(Make(Local, Local.AddDays(2))).IsValid);

    [Fact]
    public void YesterdayInSyria_IsRefused()
        => Assert.Contains(Validator.Validate(Make(Local.AddDays(-1), Local.AddDays(1))).Errors, e => e.PropertyName == "CheckIn");

    [Fact]
    public void AStayTwoYearsAndADayAway_IsRefused_ButTwoYearsIsAccepted()
    {
        var limit = Local.AddDays(ShortStayBookingPolicy.MaxAdvanceDays);

        Assert.True(Validator.Validate(Make(limit, limit.AddDays(2))).IsValid);
        Assert.Contains(Validator.Validate(Make(limit.AddDays(1), limit.AddDays(3))).Errors, e => e.PropertyName == "CheckIn");
        Assert.Contains(Validator.Validate(Make(new DateOnly(2100, 1, 1), new DateOnly(2100, 1, 3))).Errors, e => e.PropertyName == "CheckIn");
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(5, true)]
    [InlineData(6, false)]
    [InlineData(100, false)]
    [InlineData(-1, false)]
    public void Infants_AreCappedAtFive(int infants, bool valid)
        => Assert.Equal(valid, Validator.Validate(Make(Local.AddDays(3), Local.AddDays(5), infants)).IsValid);

    [Theory]
    [InlineData("2026-11-09T20:59:59Z", "2026-11-09")] // 23:59 in Damascus: still the 9th
    [InlineData("2026-11-09T21:00:00Z", "2026-11-10")] // midnight in Damascus: the 10th has begun
    [InlineData("2026-11-10T00:30:00Z", "2026-11-10")]
    public void LocalToday_FollowsSyrianTimeNotUtc(string utc, string expected)
        => Assert.Equal(
            DateOnly.Parse(expected),
            ShortStayBookingPolicy.LocalToday(DateTimeOffset.Parse(utc).UtcDateTime));
}
