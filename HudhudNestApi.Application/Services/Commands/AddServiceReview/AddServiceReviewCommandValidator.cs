using System.Linq.Expressions;
using FluentValidation;
using HudhudNestApi.Application.Common.Validation;

namespace HudhudNestApi.Application.Services.Commands.AddServiceReview;

public sealed class AddServiceReviewCommandValidator : AbstractValidator<AddServiceReviewCommand>
{
    public AddServiceReviewCommandValidator()
    {
        RuleFor(x => x.ServiceRequestId).NotEmpty();
        RuleFor(x => x.ReviewerId).NotEmpty();

        RuleFor(x => x.Rating)
            .InclusiveBetween(1, 5)
            .WithMessage("التقييم يجب أن يكون بين 1 و5.");

        foreach (var criterion in new Expression<Func<AddServiceReviewCommand, int?>>[]
        {
            x => x.QualityRating, x => x.PunctualityRating, x => x.ProfessionalismRating,
            x => x.ValueRating, x => x.ResponsivenessRating,
        })
        {
            RuleFor(criterion).InclusiveBetween(1, 5).When(x => criterion.Compile()(x) is not null)
                .WithMessage("تقييم المعيار يجب أن يكون بين 1 و5.");
        }

        RuleFor(x => x.Comment)
            .MaximumLength(1000)
            .NoNulCharacters()
            .When(x => x.Comment is not null);
    }
}
