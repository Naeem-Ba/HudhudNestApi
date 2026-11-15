using FluentValidation;
using HudhudNestApi.Application.Properties.Validators;

namespace HudhudNestApi.Application.Listings.Queries.GetAvailableFloors;

public sealed class GetAvailableFloorsQueryValidator : AbstractValidator<GetAvailableFloorsQuery>
{
    public GetAvailableFloorsQueryValidator()
    {
        RuleFor(query => query.Filter)
            .NotNull()
            .SetValidator(new PropertyFilterDtoValidator());
    }
}
