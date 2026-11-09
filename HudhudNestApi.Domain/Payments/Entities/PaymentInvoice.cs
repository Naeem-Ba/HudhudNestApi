using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Domain.Payments.Entities;

/// <summary>
/// The receipt / invoice for a settled payment, or the credit note for a refund. Immutable: seller and customer are
/// snapshots, so a later change of company details or of the customer's name never rewrites an issued document.
/// The number comes from a gapless counter incremented in the same transaction that issues the document (German rules expect consecutive numbers), so a rolled-back issue never leaves a hole.
/// </summary>
public sealed class PaymentInvoice : BaseEntity
{
    private PaymentInvoice() { }

    public string Number { get; private set; } = string.Empty;
    public PaymentInvoiceKind Kind { get; private set; }
    public Guid OrderId { get; private set; }
    public Guid? RelatedInvoiceId { get; private set; }
    public Guid? RefundId { get; private set; }
    public Guid UserId { get; private set; }
    public Guid? SubscriptionId { get; private set; }

    public string SellerName { get; private set; } = string.Empty;
    public string SellerAddress { get; private set; } = string.Empty;
    public string? SellerTaxId { get; private set; }
    public string SellerCountry { get; private set; } = string.Empty;

    public string CustomerName { get; private set; } = string.Empty;
    public string? CustomerEmail { get; private set; }
    public string? CustomerCountry { get; private set; }

    public string Description { get; private set; } = string.Empty;
    public string CurrencyCode { get; private set; } = string.Empty;
    public decimal NetAmount { get; private set; }
    public decimal TaxRatePercent { get; private set; }
    public decimal TaxAmount { get; private set; }
    public decimal GrossAmount { get; private set; }

    public DateTime IssuedAt { get; private set; }
    public DateTime? PaymentDate { get; private set; }
    public string? PaymentReference { get; private set; }
    public DateTime? PeriodStart { get; private set; }
    public DateTime? PeriodEnd { get; private set; }

    public static PaymentInvoice IssueFor(
        string number, PaymentOrder order, DateTime paidAt, string? paymentReference,
        string sellerName, string sellerAddress, string? sellerTaxId, string sellerCountry,
        string customerName, string? customerEmail, string? customerCountry, DateTime utcNow)
    {
        if (!order.IsPaid) throw new DomainException("An invoice is issued only for a paid order.");
        return new PaymentInvoice
        {
            Number = number,
            Kind = PaymentInvoiceKind.Invoice,
            OrderId = order.Id,
            UserId = order.UserId,
            SubscriptionId = order.SubscriptionId,
            SellerName = sellerName,
            SellerAddress = sellerAddress,
            SellerTaxId = sellerTaxId,
            SellerCountry = sellerCountry,
            CustomerName = customerName,
            CustomerEmail = customerEmail,
            CustomerCountry = customerCountry,
            Description = order.Description,
            CurrencyCode = order.CurrencyCode,
            NetAmount = order.TotalAmount - order.TaxAmount,
            TaxRatePercent = order.TaxRatePercent,
            TaxAmount = order.TaxAmount,
            GrossAmount = order.TotalAmount,
            IssuedAt = utcNow,
            PaymentDate = paidAt,
            PaymentReference = paymentReference,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
    }

    public static PaymentInvoice CreditNoteFor(string number, PaymentInvoice original, PaymentRefund refund, DateTime utcNow)
    {
        // A partial refund credits the same share of net and tax as of gross.
        var ratio = original.GrossAmount == 0 ? 0 : refund.Amount / original.GrossAmount;
        var net = Math.Round(original.NetAmount * ratio, 4, MidpointRounding.AwayFromZero);
        var tax = refund.Amount - net;
        return new PaymentInvoice
        {
            Number = number,
            Kind = PaymentInvoiceKind.CreditNote,
            OrderId = original.OrderId,
            RelatedInvoiceId = original.Id,
            RefundId = refund.Id,
            UserId = original.UserId,
            SubscriptionId = original.SubscriptionId,
            SellerName = original.SellerName,
            SellerAddress = original.SellerAddress,
            SellerTaxId = original.SellerTaxId,
            SellerCountry = original.SellerCountry,
            CustomerName = original.CustomerName,
            CustomerEmail = original.CustomerEmail,
            CustomerCountry = original.CustomerCountry,
            Description = original.Description,
            CurrencyCode = original.CurrencyCode,
            NetAmount = net,
            TaxRatePercent = original.TaxRatePercent,
            TaxAmount = tax,
            GrossAmount = refund.Amount,
            IssuedAt = utcNow,
            PaymentDate = refund.ProcessedAt,
            PaymentReference = refund.ProviderRefundReference,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
    }

    public void SetPeriod(DateTime start, DateTime end)
    {
        PeriodStart = start;
        PeriodEnd = end;
    }
}
