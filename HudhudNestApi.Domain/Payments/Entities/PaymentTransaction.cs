using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Domain.Payments.Entities;

/// <summary>
/// One interaction with a payment provider for an order: the checkout session that was opened, or a refund that
/// was sent. This is the provider-side ledger; PaymentOrder is the business-side record. The pair
/// (ProviderCode, ProviderReference) is unique so one provider object can never be attached to two orders.
/// </summary>
public sealed class PaymentTransaction : BaseEntity
{
    private PaymentTransaction() { }

    public Guid OrderId { get; private set; }
    public PaymentTransactionKind Kind { get; private set; }
    public string ProviderCode { get; private set; } = string.Empty;

    /// <summary>The provider's id for the checkout session / refund (never a secret).</summary>
    public string ProviderReference { get; private set; } = string.Empty;

    /// <summary>The provider's id for the settled payment, once known.</summary>
    public string? ProviderPaymentId { get; private set; }

    public decimal Amount { get; private set; }
    public string CurrencyCode { get; private set; } = string.Empty;
    public PaymentTransactionStatus Status { get; private set; }
    public string? RawStatus { get; private set; }
    public string? FailureCode { get; private set; }
    public string? CheckoutUrl { get; private set; }

    /// <summary>Provider token of the stored payment method (only when the customer agreed to automatic renewal). Never card data.</summary>
    public string? PaymentMethodRef { get; private set; }
    public DateTime? SettledAt { get; private set; }

    public static PaymentTransaction Open(
        Guid orderId, PaymentTransactionKind kind, string providerCode, string providerReference,
        decimal amount, string currencyCode, string? checkoutUrl, DateTime utcNow)
    {
        if (orderId == Guid.Empty) throw new DomainException("Order id is required.");
        if (string.IsNullOrWhiteSpace(providerCode) || string.IsNullOrWhiteSpace(providerReference))
            throw new DomainException("Provider code and reference are required.");
        if (amount <= 0) throw new DomainException("Transaction amount must be greater than zero.");

        return new PaymentTransaction
        {
            OrderId = orderId,
            Kind = kind,
            ProviderCode = providerCode,
            ProviderReference = providerReference,
            Amount = amount,
            CurrencyCode = currencyCode.ToUpperInvariant(),
            Status = PaymentTransactionStatus.Initiated,
            CheckoutUrl = checkoutUrl,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
    }

    public void Update(PaymentTransactionStatus status, string? rawStatus, string? providerPaymentId, string? failureCode, DateTime utcNow, string? paymentMethodRef = null)
    {
        PaymentMethodRef ??= paymentMethodRef is { Length: > 200 } ? paymentMethodRef[..200] : paymentMethodRef;
        // A settled transaction never moves back (out-of-order events).
        if (Status is PaymentTransactionStatus.Succeeded) return;
        Status = status;
        RawStatus = rawStatus is { Length: > 100 } ? rawStatus[..100] : rawStatus;
        ProviderPaymentId = providerPaymentId ?? ProviderPaymentId;
        FailureCode = failureCode is { Length: > 100 } ? failureCode[..100] : failureCode;
        if (status is PaymentTransactionStatus.Succeeded or PaymentTransactionStatus.Failed or PaymentTransactionStatus.Cancelled)
            SettledAt ??= utcNow;
        UpdatedAt = utcNow;
    }
}
