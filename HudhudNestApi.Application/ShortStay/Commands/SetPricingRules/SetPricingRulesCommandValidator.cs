using FluentValidation;
using HudhudNestApi.Domain.ShortStay.Enums;

namespace HudhudNestApi.Application.ShortStay.Commands.SetPricingRules;

/// <summary>
/// Security audit finding (2026-09-18): this command had no validator at all, so
/// <c>Enum.Parse&lt;PricingRuleType&gt;</c> in the handler threw an unhandled
/// <see cref="ArgumentException"/> on any unrecognized <c>RuleType</c> string, surfacing as an
/// opaque 500 instead of a clean 400 -- same class of bug as
/// UpdateShortStayListingCommandValidator, fixed the same way.
/// </summary>
public sealed class SetPricingRulesCommandValidator : AbstractValidator<SetPricingRulesCommand>
{
    public SetPricingRulesCommandValidator()
    {
        RuleFor(x => x.RoomTypeId).NotEmpty();
        RuleFor(x => x.OwnerId).NotEmpty();

        RuleForEach(x => x.Rules).ChildRules(rule =>
        {
            rule.RuleFor(r => r.RuleType)
                .Must(v => Enum.TryParse<PricingRuleType>(v, ignoreCase: true, out _))
                .WithMessage("قيمة RuleType غير معروفة.");

            rule.RuleFor(r => r.PricePerNight).GreaterThan(0);

            // The base price is the room's own price (edited with the listing), not a rule: a "Base" rule would be
            // a second source of the same number.
            rule.RuleFor(r => r.RuleType)
                .Must(v => !string.Equals(v, nameof(PricingRuleType.Base), StringComparison.OrdinalIgnoreCase))
                .WithMessage("السعر الأساسي يُعدَّل مع بيانات الإعلان، وليس كقاعدة تسعير.");

            // A weekday rule without its day, or a seasonal rule without its dates, never matches a night.
            rule.RuleFor(r => r.DayOfWeek).NotNull()
                .When(r => IsDayRule(r.RuleType))
                .WithMessage("حدّد يوم الأسبوع لهذه القاعدة.");
            rule.RuleFor(r => r.DateRangeStart).NotNull()
                .When(r => IsDatedRule(r.RuleType))
                .WithMessage("حدّد تاريخ بداية هذه القاعدة.");
            rule.RuleFor(r => r.DateRangeEnd).NotNull()
                .When(r => IsDatedRule(r.RuleType))
                .WithMessage("حدّد تاريخ نهاية هذه القاعدة.");

            rule.RuleFor(r => r.DateRangeEnd)
                .GreaterThanOrEqualTo(r => r.DateRangeStart)
                .When(r => r.DateRangeStart.HasValue && r.DateRangeEnd.HasValue)
                .WithMessage("تاريخ النهاية يجب أن يكون بعد أو يساوي تاريخ البداية.");
        });

        // One price per weekday: two rules for the same day would leave "which one applies" to chance.
        RuleFor(x => x.Rules)
            .Must(rules => rules
                .Where(r => IsDayRule(r.RuleType) && r.DayOfWeek.HasValue)
                .GroupBy(r => r.DayOfWeek!.Value)
                .All(g => g.Count() == 1))
            .WithMessage("لا يمكن تكرار يوم الأسبوع نفسه في قاعدتين.");
    }

    private static bool IsDayRule(string? type) =>
        Enum.TryParse<PricingRuleType>(type, ignoreCase: true, out var t) && t is PricingRuleType.Weekday or PricingRuleType.Weekend;

    private static bool IsDatedRule(string? type) =>
        Enum.TryParse<PricingRuleType>(type, ignoreCase: true, out var t)
        && t is PricingRuleType.Seasonal or PricingRuleType.Holiday or PricingRuleType.CustomDate;
}
