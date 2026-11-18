using FluentValidation;

namespace HudhudNestApi.Application.Listings.Commands.ChangePropertyStatus;

public sealed class ChangePropertyStatusCommandValidator : AbstractValidator<ChangePropertyStatusCommand>
{
    public ChangePropertyStatusCommandValidator()
    {
        RuleFor(command => command.PropertyId).NotEmpty();
        RuleFor(command => command.RequestingUserId).NotEmpty();

        // The JSON converter accepts numbers too, so an undefined value must be refused here.
        RuleFor(command => command.Status).IsInEnum();
    }
}
