using FluentValidation;
using HudhudNestApi.Application.Currencies.Interfaces;

namespace HudhudNestApi.Application.Common.Validation;

/// <summary>
/// Rules shared by the validators that accept free text and money from the public API.
/// Both exist because PostgreSQL rejects the value after the validator has accepted it, which
/// surfaced as an opaque 500 (QA Phase 8, P8-D01).
/// </summary>
public static class ValidationRuleExtensions
{
    /// <summary>
    /// The largest money amount a listing may carry, in the listing's own currency. The columns
    /// are numeric(18,4), so anything from 1e14 up fails at the database; 1e12 stays well inside
    /// that and is still far above any real price (a billion-dollar tower in Syrian pounds
    /// included).
    /// </summary>
    public const decimal MaxMoneyAmount = 1_000_000_000_000m;

    /// <summary>
    /// Free text may contain line breaks and tabs but no hidden control characters. PostgreSQL text cannot hold
    /// NUL (the insert would fail), and the rest (U+0001..U+001F except tab/CR/LF, U+007F..U+009F) only ever come
    /// from a paste accident or a probe: they render as nothing and break search and exports (QA Phase 26,
    /// P26-D05e). Name kept from the NUL-only version so existing call sites pick the stricter rule up.
    /// </summary>
    public static IRuleBuilderOptions<T, string?> NoNulCharacters<T>(this IRuleBuilder<T, string?> rule)
        => rule
            .Must(value => value is null || !value.Any(c => char.IsControl(c) && c != '\t' && c != '\n' && c != '\r'))
            .WithMessage("{PropertyName} contains an invalid character.")
            .WithErrorCode("INVALID_CHARACTER");

    /// <summary>
    /// Rejects NUL and every other control character (P18-D09): for short identifiers coming from
    /// public query strings (country codes and the like) no legitimate value contains any.
    /// </summary>
    public static IRuleBuilderOptions<T, string?> NoControlCharacters<T>(this IRuleBuilder<T, string?> rule)
        => rule
            .Must(value => value is null || !value.Any(char.IsControl))
            .WithMessage("{PropertyName} contains an invalid character.")
            .WithErrorCode("INVALID_CHARACTER");

    /// <summary>Area is numeric(10,2): 1e8 and above fails at the database.</summary>
    public const decimal MaxArea = 100_000_000m;

    /// <summary>
    /// A listing at exactly (0, 0) is the "null island" a client sends when it has no fix yet; the pin would sit
    /// in the Gulf of Guinea and the listing would vanish from every nearby search (QA Phase 26, P26-D05a).
    /// </summary>
    public static IRuleBuilderOptions<T, T> NotNullIsland<T>(
        this IRuleBuilder<T, T> rule, Func<T, decimal?> latitude, Func<T, decimal?> longitude)
        => rule
            .Must(x => !(latitude(x) == 0m && longitude(x) == 0m))
            .WithMessage("Latitude and Longitude must be a real location, not (0, 0).")
            .WithErrorCode("INVALID_COORDINATES");

    /// <summary>
    /// "Available from" is a move-in date: not before 2000 (1900 was accepted) and not more than five years
    /// ahead (3000 was accepted). Past dates stay valid: a flat that is free now has an old date.
    /// </summary>
    public static IRuleBuilderOptions<T, DateTime?> WithinAvailabilityRange<T>(this IRuleBuilder<T, DateTime?> rule)
        => rule
            .Must(value => value is null
                || (value.Value >= new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                    && value.Value <= DateTime.UtcNow.AddYears(5)))
            .WithMessage("{PropertyName} is outside the allowed range.")
            .WithErrorCode("DATE_OUT_OF_RANGE");

    public static IRuleBuilderOptions<T, decimal?> WithinAreaRange<T>(this IRuleBuilder<T, decimal?> rule)
        => rule
            .Must(value => value is null || value < MaxArea)
            .WithMessage("{PropertyName} is larger than the allowed maximum.")
            .WithErrorCode("AMOUNT_TOO_LARGE");

    public static IRuleBuilderOptions<T, decimal> WithinMoneyRange<T>(this IRuleBuilder<T, decimal> rule)
        => rule
            .LessThan(MaxMoneyAmount)
            .WithMessage("{PropertyName} is larger than the allowed maximum.")
            .WithErrorCode("AMOUNT_TOO_LARGE");

    public static IRuleBuilderOptions<T, decimal?> WithinMoneyRange<T>(this IRuleBuilder<T, decimal?> rule)
        => rule
            .Must(value => value is null || value < MaxMoneyAmount)
            .WithMessage("{PropertyName} is larger than the allowed maximum.")
            .WithErrorCode("AMOUNT_TOO_LARGE");

    /// <summary>
    /// A currency id the client sends must be one of the active currencies. An unknown id passed
    /// validation and failed at the foreign key, which surfaced as a 500 (QA Phase 11, P11-D03).
    /// An absent id is left to the caller's own "currency required when a price is given" rule.
    /// </summary>
    public static IRuleBuilderOptions<T, int?> MustBeActiveCurrency<T>(
        this IRuleBuilder<T, int?> rule, ICurrencyRepository currencies)
        => rule
            .MustAsync(async (id, ct) => id is null || (await currencies.GetActiveAsync(ct)).Any(c => c.Id == id))
            .WithMessage("عملة السعر غير معروفة.")
            .WithErrorCode("UNKNOWN_CURRENCY");
}
