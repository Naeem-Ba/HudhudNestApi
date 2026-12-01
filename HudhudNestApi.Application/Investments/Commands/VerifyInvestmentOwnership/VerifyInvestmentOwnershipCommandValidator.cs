using FluentValidation;
using HudhudNestApi.Application.Common.Validation;

namespace HudhudNestApi.Application.Investments.Commands.VerifyInvestmentOwnership;

public sealed class VerifyInvestmentOwnershipCommandValidator : AbstractValidator<VerifyInvestmentOwnershipCommand>
{
    public VerifyInvestmentOwnershipCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.AdministratorUserId).NotEmpty();
        RuleFor(x => x.Note).MaximumLength(1000).NoNulCharacters();
    }
}
