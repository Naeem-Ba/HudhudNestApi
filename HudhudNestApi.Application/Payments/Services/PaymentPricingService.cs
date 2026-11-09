using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Currencies.Interfaces;
using HudhudNestApi.Application.Payments.Dtos;
using HudhudNestApi.Application.Plans.Interfaces;
using HudhudNestApi.Application.Users.Interfaces;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Domain.Payments.Enums;
using HudhudNestApi.Domain.Plans.Constants;
using HudhudNestApi.Domain.Plans.Entities;

namespace HudhudNestApi.Application.Payments.Services;

/// <summary>Everything the server decided about a price. The client sends none of these numbers.</summary>
public sealed record PricedProduct(
    PaymentProductType ProductType,
    string? ProductCode,
    Guid? PlanId,
    Guid? PropertyId,
    string Description,
    BillingInterval Interval,
    int PeriodDays,
    string CurrencyCode,
    decimal UnitAmount,
    decimal DiscountAmount,
    decimal TaxRatePercent,
    decimal TaxAmount,
    decimal TotalAmount,
    decimal ExchangeRateToUsd,
    decimal TotalAmountUsd,
    string PriceSource,
    bool PricesIncludeTax,
    string? BillingCountry);

public interface IPaymentPricingService
{
    /// <summary>Prices a product for a user, or throws a typed exception explaining why it cannot be bought.</summary>
    Task<PricedProduct> QuoteAsync(Guid userId, QuoteRequest request, CancellationToken ct = default);

    /// <summary>Re-prices a plan for an automatic renewal (no eligibility rules about upgrades).</summary>
    Task<PricedProduct> QuotePlanRenewalAsync(Guid userId, string planTier, BillingInterval interval, string currencyCode, CancellationToken ct = default);
}

/// <summary>
/// Server-side price list. Base prices are the platform's existing ones (Plan.PriceUsd for plans, the listing-lifecycle
/// constants for fees) in USD, converted to the customer's currency with the rate in force NOW and frozen on the order.
/// Money maths is decimal and rounded to the currency's own decimal places.
/// </summary>
public sealed class PaymentPricingService : IPaymentPricingService
{
    private readonly IPlanRepository _plans;
    private readonly ICurrencyRepository _currencies;
    private readonly IUserAccountRepository _accounts;
    private readonly IPaymentOptionsAccessor _options;
    private readonly TimeProvider _clock;

    public PaymentPricingService(
        IPlanRepository plans,
        ICurrencyRepository currencies,
        IUserAccountRepository accounts,
        IPaymentOptionsAccessor options,
        TimeProvider clock)
    {
        _plans = plans;
        _currencies = currencies;
        _accounts = accounts;
        _options = options;
        _clock = clock;
    }

    public async Task<PricedProduct> QuoteAsync(Guid userId, QuoteRequest request, CancellationToken ct = default)
    {
        if (!Enum.TryParse<PaymentProductType>(request.ProductType, ignoreCase: true, out var productType) || !Enum.IsDefined(productType))
            throw new ValidationException(nameof(request.ProductType), "Unknown product type.", "PAYMENT_PRODUCT_UNKNOWN");

        if (!Enum.TryParse<BillingInterval>(request.Interval, ignoreCase: true, out var interval) || !Enum.IsDefined(interval))
            throw new ValidationException(nameof(request.Interval), "Unknown billing interval.", "PAYMENT_INTERVAL_UNKNOWN");

        var account = await _accounts.GetByIdAsync(userId, ct)
            ?? throw new NotFoundException("Account was not found.");

        var currency = await ResolveCurrencyAsync(request.CurrencyCode, ct);
        var country = NormalizeCountry(request.BillingCountry) ?? NormalizeCountry(account.CountryCode);

        switch (productType)
        {
            case PaymentProductType.PlanSubscription:
                {
                    if (string.IsNullOrWhiteSpace(request.PlanTier))
                        throw new ValidationException(nameof(request.PlanTier), "A plan tier is required.", "PLAN_TIER_REQUIRED");
                    if (interval is not (BillingInterval.Monthly or BillingInterval.Yearly))
                        throw new ValidationException(nameof(request.Interval), "A plan is bought monthly or yearly.", "PAYMENT_INTERVAL_INVALID");

                    var plan = await RequirePurchasablePlanAsync(request.PlanTier!, ct);
                    await EnsureNotAlreadyOnHigherPlanAsync(account, plan, ct);
                    return PricePlan(plan, interval, currency, country);
                }

            case PaymentProductType.FeaturedListing:
            case PaymentProductType.ListingExtension:
                {
                    if (request.PropertyId is not { } propertyId || propertyId == Guid.Empty)
                        throw new ValidationException(nameof(request.PropertyId), "A listing is required.", "PAYMENT_PROPERTY_REQUIRED");
                    if (interval != BillingInterval.OneTime)
                        throw new ValidationException(nameof(request.Interval), "A listing fee is a one-time payment.", "PAYMENT_INTERVAL_INVALID");

                    var featured = productType == PaymentProductType.FeaturedListing;
                    var usd = featured ? ListingLifecyclePolicy.FeaturedListingFeeUsd : ListingLifecyclePolicy.SingleListingExtensionFeeUsd;
                    var days = (int)(featured ? ListingLifecyclePolicy.FeaturedPeriod : ListingLifecyclePolicy.PublicationPeriod).TotalDays;
                    var description = featured
                        ? $"Featured placement for one listing, {days} days"
                        : $"Listing extension, {days} days";
                    var source = featured ? "listing-policy:featured-fee-usd" : "listing-policy:extension-fee-usd";

                    return Price(productType, null, null, propertyId, description, BillingInterval.OneTime, days, currency, usd, 0m, country, source);
                }

            default:
                throw new ValidationException(nameof(request.ProductType), "Unknown product type.", "PAYMENT_PRODUCT_UNKNOWN");
        }
    }

    public async Task<PricedProduct> QuotePlanRenewalAsync(
        Guid userId, string planTier, BillingInterval interval, string currencyCode, CancellationToken ct = default)
    {
        var account = await _accounts.GetByIdAsync(userId, ct)
            ?? throw new NotFoundException("Account was not found.");
        var currency = await ResolveCurrencyAsync(currencyCode, ct);
        var plan = await RequirePurchasablePlanAsync(planTier, ct);
        return PricePlan(plan, interval, currency, NormalizeCountry(account.CountryCode));
    }

    private async Task<Plan> RequirePurchasablePlanAsync(string tier, CancellationToken ct)
    {
        var plan = await _plans.GetByTierAsync(tier.Trim().ToLowerInvariant(), ct);
        if (plan is null)
            throw new ValidationException("PlanTier", $"'{tier}' is not a known, active plan.", "PLAN_TIER_UNKNOWN");

        if (!string.Equals(plan.PriceKind, "monthly", StringComparison.Ordinal) || plan.PriceUsd is not > 0m)
            throw new ValidationException("PlanTier", "This plan is not sold online. Contact us.", "PLAN_NOT_PURCHASABLE");

        return plan;
    }

    private async Task EnsureNotAlreadyOnHigherPlanAsync(Domain.Users.Entities.UserAccount account, Plan target, CancellationToken ct)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        if (account.PlanId is not { } currentId || !account.HasActivePlanBenefits(now) || currentId == target.Id)
            return;

        var current = await _plans.GetByIdAsync(currentId, ct);
        if (current is null || string.Equals(current.Tier, PlanTiers.Free, StringComparison.OrdinalIgnoreCase))
            return;

        // "contact" plans have no price: they rank above everything sold online.
        var currentRank = current.PriceUsd ?? decimal.MaxValue;
        if (currentRank > (target.PriceUsd ?? decimal.MaxValue))
            throw new ConflictException(
                "You are on a higher plan. A downgrade is scheduled for the end of your current period instead of being bought.",
                "PAYMENT_DOWNGRADE_USES_CHANGE_PLAN");
    }

    private PricedProduct PricePlan(Plan plan, BillingInterval interval, Currency currency, string? country)
    {
        var monthlyUsd = plan.PriceUsd!.Value;
        var options = _options.Value;

        // Yearly = twelve months minus the configured discount (default 0 — a commercial decision, not invented here).
        var baseUsd = interval == BillingInterval.Yearly ? monthlyUsd * 12m : monthlyUsd;
        var discountPercent = interval == BillingInterval.Yearly ? Math.Clamp(options.YearlyDiscountPercent, 0m, 90m) : 0m;
        var label = interval == BillingInterval.Yearly ? "yearly" : "monthly";

        return Price(
            PaymentProductType.PlanSubscription, plan.Tier, plan.Id, null,
            $"HudhudNest {char.ToUpperInvariant(plan.Tier[0])}{plan.Tier[1..]} plan, {label}",
            interval, 0, currency, baseUsd, discountPercent, country,
            $"plan:{plan.Tier}@usd-catalog:{monthlyUsd.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
    }

    private PricedProduct Price(
        PaymentProductType type, string? code, Guid? planId, Guid? propertyId, string description,
        BillingInterval interval, int periodDays, Currency currency, decimal baseUsd, decimal discountPercent,
        string? country, string source)
    {
        var places = Math.Clamp(currency.DecimalPlaces, 0, 4);
        var unit = Round(baseUsd * currency.ExchangeRateToUSD, places);
        var minimum = (decimal)Math.Pow(10, -places);
        if (unit < minimum) unit = minimum;

        var discount = Round(unit * discountPercent / 100m, places);
        var afterDiscount = unit - discount;

        var tax = _options.Value.Tax;
        var rate = country is not null && tax.RatesByCountry.TryGetValue(country, out var countryRate)
            ? countryRate
            : tax.DefaultRatePercent;
        rate = Math.Max(0m, rate);

        decimal taxAmount, total;
        if (tax.PricesIncludeTax)
        {
            total = afterDiscount;
            taxAmount = rate == 0m ? 0m : Round(total - total / (1m + rate / 100m), places);
        }
        else
        {
            taxAmount = Round(afterDiscount * rate / 100m, places);
            total = afterDiscount + taxAmount;
        }

        if (total <= 0m) throw new ValidationException("CurrencyCode", "The amount is too small to charge.", "PAYMENT_AMOUNT_TOO_SMALL");

        var totalUsd = Math.Round(total / currency.ExchangeRateToUSD, 4, MidpointRounding.AwayFromZero);

        return new PricedProduct(
            type, code, planId, propertyId, description, interval, periodDays, currency.Code.Trim().ToUpperInvariant(),
            unit, discount, rate, taxAmount, total, currency.ExchangeRateToUSD, totalUsd,
            $"{source}|rate:{currency.ExchangeRateToUSD.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            tax.PricesIncludeTax, country);
    }

    private async Task<Currency> ResolveCurrencyAsync(string? code, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Trim().Length != 3)
            throw new ValidationException("CurrencyCode", "A 3-letter currency code is required.", "PAYMENT_CURRENCY_INVALID");

        // Currencies.Code is a fixed-length CHAR column, so the stored value comes back space-padded ("USD  ").
        var active = await _currencies.GetActiveAsync(ct);
        var currency = active.FirstOrDefault(c => string.Equals(c.Code.Trim(), code.Trim(), StringComparison.OrdinalIgnoreCase));
        if (currency is null || currency.ExchangeRateToUSD <= 0m)
            throw new ValidationException("CurrencyCode", $"Currency '{code}' is not supported.", "PAYMENT_CURRENCY_UNSUPPORTED");
        return currency;
    }

    private static decimal Round(decimal value, int places) => Math.Round(value, places, MidpointRounding.AwayFromZero);

    private static string? NormalizeCountry(string? country)
        => string.IsNullOrWhiteSpace(country) || country.Trim().Length != 2 ? null : country.Trim().ToUpperInvariant();
}

/// <summary>Thin wrapper so services depend on a value, not on the options container.</summary>
public interface IPaymentOptionsAccessor
{
    PaymentOptions Value { get; }
}

public sealed class PaymentOptionsAccessor : IPaymentOptionsAccessor
{
    private readonly IOptionsMonitor<PaymentOptions> _monitor;
    public PaymentOptionsAccessor(IOptionsMonitor<PaymentOptions> monitor) => _monitor = monitor;
    public PaymentOptions Value => _monitor.CurrentValue;
}
