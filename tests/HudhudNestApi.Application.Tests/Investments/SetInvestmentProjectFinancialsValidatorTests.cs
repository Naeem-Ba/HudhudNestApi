using HudhudNestApi.Application.Investments.Commands.SetInvestmentProjectFinancials;

namespace HudhudNestApi.Application.Tests.Investments;

/// <summary>Investment audit INV-08: the stated profit must be consistent with the stated revenue and costs.</summary>
public sealed class SetInvestmentProjectFinancialsValidatorTests
{
    private static SetInvestmentProjectFinancialsCommand Command(
        decimal purchase, decimal other, decimal revenue, decimal profit) =>
        new(Guid.NewGuid(), purchase, other, 0m, 0m, 0m, 0m, 0m, 0m, 0m, revenue, profit);

    private static readonly SetInvestmentProjectFinancialsCommandValidator Validator = new();

    [Theory]
    [InlineData(1000, 0, 1500, 500)]   // exactly revenue - costs
    [InlineData(1000, 100, 1500, 400)] // below it
    [InlineData(1000, 0, 0, 0)]        // nothing entered on the revenue side yet
    [InlineData(1000, 0, 900, 0)]      // a loss is not a profit claim
    public void ConsistentFigures_AreAccepted(decimal purchase, decimal other, decimal revenue, decimal profit)
        => Assert.True(Validator.Validate(Command(purchase, other, revenue, profit)).IsValid);

    [Theory]
    [InlineData(1000, 0, 1500, 501)]   // one over
    [InlineData(1000, 0, 900, 1)]      // profit although revenue is below cost
    [InlineData(0, 0, 0, 1)]           // profit with no revenue
    public void ProfitAboveRevenueMinusCosts_IsRejected(decimal purchase, decimal other, decimal revenue, decimal profit)
    {
        var result = Validator.Validate(Command(purchase, other, revenue, profit));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.PropertyName == "ExpectedProfit");
    }

    [Fact]
    public void HugeValues_AreRejected_WithoutThrowing()
    {
        var huge = decimal.MaxValue;
        var command = new SetInvestmentProjectFinancialsCommand(
            Guid.NewGuid(), huge, huge, huge, huge, huge, huge, huge, huge, huge, huge, huge);

        Assert.False(Validator.Validate(command).IsValid);
    }
}
