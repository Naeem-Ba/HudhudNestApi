using FluentValidation;
using HudhudNestApi.Application.Common.Validation;

namespace HudhudNestApi.Application.Investments.Commands.SetInvestmentProjectFinancials;

public sealed class SetInvestmentProjectFinancialsCommandValidator
    : AbstractValidator<SetInvestmentProjectFinancialsCommand>
{
    public SetInvestmentProjectFinancialsCommandValidator()
    {
        RuleFor(x => x.InvestmentProjectId).NotEmpty();

        RuleFor(x => x.PurchasePrice).GreaterThanOrEqualTo(0).WithinMoneyRange();
        RuleFor(x => x.RenovationCost).GreaterThanOrEqualTo(0).WithinMoneyRange();
        RuleFor(x => x.ConstructionCost).GreaterThanOrEqualTo(0).WithinMoneyRange();
        RuleFor(x => x.Taxes).GreaterThanOrEqualTo(0).WithinMoneyRange();
        RuleFor(x => x.NotaryCost).GreaterThanOrEqualTo(0).WithinMoneyRange();
        RuleFor(x => x.BrokerCost).GreaterThanOrEqualTo(0).WithinMoneyRange();
        RuleFor(x => x.FinancingCost).GreaterThanOrEqualTo(0).WithinMoneyRange();
        RuleFor(x => x.OperatingCost).GreaterThanOrEqualTo(0).WithinMoneyRange();
        RuleFor(x => x.ContingencyReserve).GreaterThanOrEqualTo(0).WithinMoneyRange();
        RuleFor(x => x.ExpectedRevenue).GreaterThanOrEqualTo(0).WithinMoneyRange();
        RuleFor(x => x.ExpectedProfit).GreaterThanOrEqualTo(0).WithinMoneyRange();

        // Audit INV-08: a stated profit cannot exceed what the stated revenue leaves after the stated costs. A zero
        // profit stays allowed so a draft can be saved before the revenue side is known.
        RuleFor(x => x)
            .Must(x => x.ExpectedProfit <= x.ExpectedRevenue - TotalCost(x))
            .When(x => x.ExpectedProfit > 0)
            .WithName(nameof(SetInvestmentProjectFinancialsCommand.ExpectedProfit))
            .WithMessage("الربح المتوقع لا يمكن أن يتجاوز الإيراد المتوقع مطروحًا منه إجمالي التكاليف.");
    }

    // Absurd inputs are already rejected by WithinMoneyRange; this only keeps their sum from throwing.
    private static decimal TotalCost(SetInvestmentProjectFinancialsCommand x)
    {
        try
        {
            return x.PurchasePrice + x.RenovationCost + x.ConstructionCost + x.Taxes + x.NotaryCost +
                   x.BrokerCost + x.FinancingCost + x.OperatingCost + x.ContingencyReserve;
        }
        catch (OverflowException)
        {
            return decimal.MaxValue;
        }
    }
}
