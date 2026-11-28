using HudhudNestApi.Application.ShortStay.Commands.SetPricingRules;

namespace HudhudNestApi.Application.Tests.ShortStay;

public sealed class SetPricingRulesCommandValidatorTests
{
    private readonly SetPricingRulesCommandValidator _sut = new();

    private static SetPricingRulesCommand Command(params PricingRuleInput[] rules) =>
        new(Guid.NewGuid(), Guid.NewGuid(), rules);

    [Fact]
    public void WeekdayRuleWithItsDay_IsValid() =>
        Assert.True(_sut.Validate(Command(new PricingRuleInput("Weekday", DayOfWeek.Friday, null, null, 90m))).IsValid);

    [Theory]
    [InlineData("Weekday")]
    [InlineData("Weekend")]
    public void DayRuleWithoutADay_IsRejected(string type) =>
        Assert.False(_sut.Validate(Command(new PricingRuleInput(type, null, null, null, 90m))).IsValid);

    [Fact]
    public void BaseRule_IsRejected_BecauseTheBasePriceBelongsToTheRoom() =>
        Assert.False(_sut.Validate(Command(new PricingRuleInput("Base", null, null, null, 90m))).IsValid);

    [Fact]
    public void SeasonalRuleWithoutDates_IsRejected() =>
        Assert.False(_sut.Validate(Command(new PricingRuleInput("Seasonal", null, null, null, 90m))).IsValid);

    [Fact]
    public void SeasonalRuleWithDates_IsValid() =>
        Assert.True(_sut.Validate(Command(new PricingRuleInput("Seasonal", null, new DateOnly(2026, 12, 20), new DateOnly(2027, 1, 2), 90m))).IsValid);

    [Fact]
    public void TheSameWeekdayTwice_IsRejected() =>
        Assert.False(_sut.Validate(Command(
            new PricingRuleInput("Weekday", DayOfWeek.Friday, null, null, 90m),
            new PricingRuleInput("Weekend", DayOfWeek.Friday, null, null, 95m))).IsValid);

    [Fact]
    public void ZeroPrice_IsRejected() =>
        Assert.False(_sut.Validate(Command(new PricingRuleInput("Weekday", DayOfWeek.Friday, null, null, 0m))).IsValid);
}
