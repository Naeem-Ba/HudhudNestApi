using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Domain.Payments.Entities;

/// <summary>
/// One purchase, priced by the server, with the price frozen at the moment of purchase.
///
/// Everything that describes WHAT was bought and for HOW MUCH is a snapshot: later changes to a plan's price,
/// the exchange rate or the user's preferred currency never touch an existing order. Money is decimal, the
/// currency is the one the customer was charged in, and the order is only ever moved forward by
/// <see cref="TransitionTo"/> — the state machine below is the single place that decides which moves are legal.
///
/// Nothing on the client decides an order succeeded: the only code that calls <see cref="MarkSucceeded"/> is the
/// webhook / reconciliation path, after the provider's own confirmation was verified.
/// </summary>
public sealed class PaymentOrder : BaseEntity
{
    private PaymentOrder() { }

    /// <summary>Human-readable, unguessable-enough reference quoted to support (HN-yyyyMMdd-XXXXXXXX).</summary>
    public string OrderNumber { get; private set; } = string.Empty;

    public Guid UserId { get; private set; }

    public PaymentProductType ProductType { get; private set; }

    /// <summary>Plan tier for a subscription purchase (basic, premium…); null otherwise.</summary>
    public string? ProductCode { get; private set; }

    /// <summary>The plan id for a subscription purchase; null otherwise.</summary>
    public Guid? PlanId { get; private set; }

    /// <summary>The listing a fee is for (featured / extension); null for a plan.</summary>
    public Guid? PropertyId { get; private set; }

    /// <summary>Description frozen at purchase time (what the customer was shown).</summary>
    public string Description { get; private set; } = string.Empty;

    public BillingInterval BillingInterval { get; private set; }

    /// <summary>For one-time products the number of days granted; 0 for calendar-based subscriptions.</summary>
    public int PeriodDays { get; private set; }

    // ── price snapshot ───────────────────────────────────────────────────────────────────────────────
    /// <summary>ISO 4217 code of the currency the customer is charged in. Never changed after creation.</summary>
    public string CurrencyCode { get; private set; } = string.Empty;

    /// <summary>Price before discount and tax, in <see cref="CurrencyCode"/>.</summary>
    public decimal UnitAmount { get; private set; }
    public decimal DiscountAmount { get; private set; }
    public decimal TaxRatePercent { get; private set; }
    public decimal TaxAmount { get; private set; }
    /// <summary>What the customer pays: unit − discount + tax.</summary>
    public decimal TotalAmount { get; private set; }

    /// <summary>The same total in USD at <see cref="ExchangeRateToUsd"/> (reporting only).</summary>
    public decimal TotalAmountUsd { get; private set; }
    public decimal ExchangeRateToUsd { get; private set; }

    /// <summary>Where the price came from (e.g. "plan:premium@usd-catalog"); audit aid.</summary>
    public string PriceSource { get; private set; } = string.Empty;

    // ── state ────────────────────────────────────────────────────────────────────────────────────────
    public PaymentOrderStatus Status { get; private set; } = PaymentOrderStatus.Created;
    public PaymentChannel Channel { get; private set; } = PaymentChannel.ExternalProvider;
    public string? ProviderCode { get; private set; }

    /// <summary>Client-supplied key; unique per user so a retried request returns the same order.</summary>
    public string IdempotencyKey { get; private set; } = string.Empty;
    public string CorrelationId { get; private set; } = string.Empty;

    public DateTime ExpiresAt { get; private set; }
    public DateTime? PaidAt { get; private set; }
    public string? FailureCode { get; private set; }
    public decimal RefundedAmount { get; private set; }

    /// <summary>
    /// For listing fees: the existing fee Transaction (the platform's listing-fee ledger row) this order pays. Delivery reuses
    /// the existing confirm handlers, so eligibility and side effects stay in one place.
    /// </summary>
    public Guid? FeeTransactionId { get; private set; }

    /// <summary>True when this order is an automatic renewal charge made by the subscription engine.</summary>
    public bool IsRenewal { get; private set; }
    public Guid? SubscriptionId { get; private set; }

    // ── renewal consent (what the customer agreed to when ticking "renew automatically") ─────────────
    public bool AutoRenewRequested { get; private set; }
    public DateTime? ConsentAcceptedAt { get; private set; }
    public string? ConsentTermsVersion { get; private set; }

    public static PaymentOrder Create(
        Guid userId,
        PaymentProductType productType,
        string? productCode,
        Guid? planId,
        Guid? propertyId,
        string description,
        BillingInterval interval,
        int periodDays,
        string currencyCode,
        decimal unitAmount,
        decimal discountAmount,
        decimal taxRatePercent,
        decimal taxAmount,
        decimal totalAmount,
        decimal exchangeRateToUsd,
        string priceSource,
        string idempotencyKey,
        string correlationId,
        DateTime expiresAt,
        DateTime utcNow,
        bool isRenewal = false,
        Guid? subscriptionId = null,
        bool autoRenewRequested = false,
        DateTime? consentAcceptedAt = null,
        string? consentTermsVersion = null)
    {
        if (userId == Guid.Empty) throw new DomainException("User id is required.");
        if (string.IsNullOrWhiteSpace(currencyCode) || currencyCode.Length != 3)
            throw new DomainException("A 3-letter currency code is required.");
        if (unitAmount <= 0) throw new DomainException("Order amount must be greater than zero.");
        if (discountAmount < 0 || discountAmount > unitAmount) throw new DomainException("Invalid discount.");
        if (taxAmount < 0 || taxRatePercent < 0) throw new DomainException("Invalid tax.");
        if (exchangeRateToUsd <= 0) throw new DomainException("Invalid exchange rate.");
        if (string.IsNullOrWhiteSpace(idempotencyKey)) throw new DomainException("An idempotency key is required.");
        if (expiresAt <= utcNow) throw new DomainException("Order expiry must be in the future.");
        if (autoRenewRequested && (consentAcceptedAt is null || string.IsNullOrWhiteSpace(consentTermsVersion)))
            throw new DomainException("Automatic renewal needs a recorded consent.");

        var rounded = totalAmount;
        if (rounded <= 0) throw new DomainException("Order total must be greater than zero.");

        return new PaymentOrder
        {
            OrderNumber = NewOrderNumber(utcNow),
            UserId = userId,
            ProductType = productType,
            ProductCode = productCode,
            PlanId = planId,
            PropertyId = propertyId,
            Description = description.Length > 300 ? description[..300] : description,
            BillingInterval = interval,
            PeriodDays = periodDays,
            CurrencyCode = currencyCode.ToUpperInvariant(),
            UnitAmount = unitAmount,
            DiscountAmount = discountAmount,
            TaxRatePercent = taxRatePercent,
            TaxAmount = taxAmount,
            TotalAmount = rounded,
            ExchangeRateToUsd = exchangeRateToUsd,
            TotalAmountUsd = Math.Round(rounded / exchangeRateToUsd, 4, MidpointRounding.AwayFromZero),
            PriceSource = priceSource,
            IdempotencyKey = idempotencyKey,
            CorrelationId = correlationId,
            ExpiresAt = expiresAt,
            IsRenewal = isRenewal,
            SubscriptionId = subscriptionId,
            AutoRenewRequested = autoRenewRequested,
            ConsentAcceptedAt = consentAcceptedAt,
            ConsentTermsVersion = consentTermsVersion,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
    }

    private static string NewOrderNumber(DateTime utcNow)
    {
        // 8 characters from an unambiguous alphabet: 32^8 ≈ 1.1e12 possibilities.
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        Span<byte> bytes = stackalloc byte[8];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        var chars = new char[8];
        for (var i = 0; i < 8; i++) chars[i] = alphabet[bytes[i] % alphabet.Length];
        return $"HN-{utcNow:yyyyMMdd}-{new string(chars)}";
    }

    // ── state machine ────────────────────────────────────────────────────────────────────────────────
    private static readonly IReadOnlyDictionary<PaymentOrderStatus, PaymentOrderStatus[]> Allowed =
        new Dictionary<PaymentOrderStatus, PaymentOrderStatus[]>
        {
            [PaymentOrderStatus.Created] = [PaymentOrderStatus.Pending, PaymentOrderStatus.Processing, PaymentOrderStatus.Succeeded, PaymentOrderStatus.Failed, PaymentOrderStatus.Cancelled, PaymentOrderStatus.Expired],
            [PaymentOrderStatus.Pending] = [PaymentOrderStatus.Processing, PaymentOrderStatus.Succeeded, PaymentOrderStatus.Failed, PaymentOrderStatus.Cancelled, PaymentOrderStatus.Expired],
            [PaymentOrderStatus.Processing] = [PaymentOrderStatus.Pending, PaymentOrderStatus.Succeeded, PaymentOrderStatus.Failed, PaymentOrderStatus.Cancelled, PaymentOrderStatus.Expired],
            // A provider can confirm money after we gave up (late webhook, out-of-order delivery): honour the money.
            [PaymentOrderStatus.Failed] = [PaymentOrderStatus.Succeeded],
            [PaymentOrderStatus.Cancelled] = [PaymentOrderStatus.Succeeded],
            [PaymentOrderStatus.Expired] = [PaymentOrderStatus.Succeeded],
            [PaymentOrderStatus.Succeeded] = [PaymentOrderStatus.RefundPending, PaymentOrderStatus.PartiallyRefunded, PaymentOrderStatus.Refunded, PaymentOrderStatus.Disputed],
            [PaymentOrderStatus.RefundPending] = [PaymentOrderStatus.Succeeded, PaymentOrderStatus.PartiallyRefunded, PaymentOrderStatus.Refunded, PaymentOrderStatus.Disputed],
            [PaymentOrderStatus.PartiallyRefunded] = [PaymentOrderStatus.RefundPending, PaymentOrderStatus.Refunded, PaymentOrderStatus.Disputed],
            [PaymentOrderStatus.Disputed] = [PaymentOrderStatus.Succeeded, PaymentOrderStatus.Refunded, PaymentOrderStatus.PartiallyRefunded],
            [PaymentOrderStatus.Refunded] = [],
        };

    public bool CanTransitionTo(PaymentOrderStatus next)
        => Status == next || (Allowed.TryGetValue(Status, out var list) && list.Contains(next));

    /// <summary>True once the money is (or was) received and the order is past the point of choosing a payment.</summary>
    public bool IsPaid => PaidAt is not null;

    public bool IsOpen => Status is PaymentOrderStatus.Created or PaymentOrderStatus.Pending or PaymentOrderStatus.Processing;

    private void TransitionTo(PaymentOrderStatus next, DateTime utcNow)
    {
        if (Status == next) return;
        if (!CanTransitionTo(next))
            throw new DomainException($"Illegal payment order transition {Status} → {next}.");
        Status = next;
        UpdatedAt = utcNow;
    }

    public void AttachProvider(string providerCode, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(providerCode)) throw new DomainException("Provider code is required.");
        if (Status != PaymentOrderStatus.Created) throw new DomainException("Only a new order can be given a provider.");
        ProviderCode = providerCode;
        UpdatedAt = utcNow;
    }

    public void LinkFeeTransaction(Guid feeTransactionId, DateTime utcNow)
    {
        if (ProductType == PaymentProductType.PlanSubscription) throw new DomainException("Only a listing-fee order links a fee transaction.");
        FeeTransactionId = feeTransactionId;
        UpdatedAt = utcNow;
    }

    public void MarkPending(DateTime utcNow) => TransitionTo(PaymentOrderStatus.Pending, utcNow);

    public void MarkProcessing(DateTime utcNow) => TransitionTo(PaymentOrderStatus.Processing, utcNow);

    /// <summary>Called only after the provider's confirmation was verified. Idempotent.</summary>
    public void MarkSucceeded(DateTime paidAt, DateTime utcNow)
    {
        if (Status == PaymentOrderStatus.Succeeded) return;
        if (IsPaid && Status is PaymentOrderStatus.RefundPending or PaymentOrderStatus.PartiallyRefunded or PaymentOrderStatus.Refunded or PaymentOrderStatus.Disputed)
            return; // already paid; a repeat success event changes nothing
        TransitionTo(PaymentOrderStatus.Succeeded, utcNow);
        PaidAt ??= paidAt;
        FailureCode = null;
    }

    public void MarkFailed(string? failureCode, DateTime utcNow)
    {
        if (IsPaid) return; // a failure event that arrives after success is out of order: ignore it
        TransitionTo(PaymentOrderStatus.Failed, utcNow);
        FailureCode = Truncate(failureCode, 100);
    }

    public void Cancel(DateTime utcNow)
    {
        if (IsPaid) throw new DomainException("A paid order cannot be cancelled; request a refund instead.");
        TransitionTo(PaymentOrderStatus.Cancelled, utcNow);
    }

    public void Expire(DateTime utcNow)
    {
        if (IsPaid || !IsOpen) return;
        TransitionTo(PaymentOrderStatus.Expired, utcNow);
    }

    public void MarkDisputed(DateTime utcNow) => TransitionTo(PaymentOrderStatus.Disputed, utcNow);

    public void MarkRefundPending(DateTime utcNow)
    {
        if (!IsPaid) throw new DomainException("Only a paid order can be refunded.");
        if (Status is PaymentOrderStatus.Refunded) throw new DomainException("The order is already fully refunded.");
        TransitionTo(PaymentOrderStatus.RefundPending, utcNow);
    }

    /// <summary>The refund request was settled without a provider refund (rejected / failed): back to the paid state.</summary>
    public void RestoreAfterRefundOutcome(DateTime utcNow)
    {
        if (Status != PaymentOrderStatus.RefundPending) return;
        Status = RefundedAmount > 0 ? PaymentOrderStatus.PartiallyRefunded : PaymentOrderStatus.Succeeded;
        UpdatedAt = utcNow;
    }

    /// <summary>Records a refund the provider confirmed. Over-refunding is impossible.</summary>
    public void ApplyRefund(decimal amount, DateTime utcNow)
    {
        if (!IsPaid) throw new DomainException("Only a paid order can be refunded.");
        if (amount <= 0) throw new DomainException("Refund amount must be greater than zero.");
        if (RefundedAmount + amount > TotalAmount)
            throw new DomainException("The refund would exceed the amount paid.");

        RefundedAmount += amount;
        var next = RefundedAmount == TotalAmount ? PaymentOrderStatus.Refunded : PaymentOrderStatus.PartiallyRefunded;
        if (Status != next)
        {
            // From RefundPending / Succeeded / Disputed / PartiallyRefunded straight to the settled state.
            if (!CanTransitionTo(next)) throw new DomainException($"Illegal payment order transition {Status} → {next}.");
            Status = next;
        }
        UpdatedAt = utcNow;
    }

    public decimal RefundableAmount => IsPaid ? TotalAmount - RefundedAmount : 0m;

    private static string? Truncate(string? value, int max)
        => string.IsNullOrWhiteSpace(value) ? null : (value.Length > max ? value[..max] : value);
}
