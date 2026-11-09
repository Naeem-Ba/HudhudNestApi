using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Domain.Payments.Entities;

/// <summary>
/// A request to return money for an order. It is always raised first (by the customer, an administrator, or the
/// system when a paid entitlement could not be delivered) and only becomes real money when the provider confirms.
/// </summary>
public sealed class PaymentRefund : BaseEntity
{
    private PaymentRefund() { }

    public Guid OrderId { get; private set; }
    public decimal Amount { get; private set; }
    public string CurrencyCode { get; private set; } = string.Empty;
    public string Reason { get; private set; } = string.Empty;
    public RefundSource Source { get; private set; }
    public RefundStatus Status { get; private set; } = RefundStatus.Requested;
    public Guid? RequestedByUserId { get; private set; }
    public Guid? DecidedByUserId { get; private set; }
    public DateTime? DecidedAt { get; private set; }
    public string? DecisionNote { get; private set; }
    public string? ProviderRefundReference { get; private set; }
    public string? FailureReason { get; private set; }
    public DateTime? ProcessedAt { get; private set; }

    /// <summary>Unique per refund request so a retried call cannot raise two refunds for one intent.</summary>
    public string IdempotencyKey { get; private set; } = string.Empty;

    public static PaymentRefund Request(
        Guid orderId, decimal amount, string currencyCode, string reason, RefundSource source,
        Guid? requestedBy, string idempotencyKey, DateTime utcNow)
    {
        if (orderId == Guid.Empty) throw new DomainException("Order id is required.");
        if (amount <= 0) throw new DomainException("Refund amount must be greater than zero.");
        if (string.IsNullOrWhiteSpace(reason)) throw new DomainException("A refund reason is required.");
        if (string.IsNullOrWhiteSpace(idempotencyKey)) throw new DomainException("An idempotency key is required.");

        return new PaymentRefund
        {
            OrderId = orderId,
            Amount = amount,
            CurrencyCode = currencyCode.ToUpperInvariant(),
            Reason = reason.Trim().Length > 500 ? reason.Trim()[..500] : reason.Trim(),
            Source = source,
            RequestedByUserId = requestedBy,
            IdempotencyKey = idempotencyKey,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
    }

    public void Approve(Guid adminUserId, string? note, DateTime utcNow)
    {
        EnsureStatus(RefundStatus.Requested);
        Status = RefundStatus.Approved;
        Decide(adminUserId, note, utcNow);
    }

    public void Reject(Guid adminUserId, string? note, DateTime utcNow)
    {
        EnsureStatus(RefundStatus.Requested);
        Status = RefundStatus.Rejected;
        Decide(adminUserId, note, utcNow);
    }

    /// <summary>The provider accepted the refund but has not settled it yet; the settlement webhook finishes it.</summary>
    public void SetProviderReference(string providerRefundReference, DateTime utcNow)
    {
        ProviderRefundReference = providerRefundReference.Length > 120 ? providerRefundReference[..120] : providerRefundReference;
        UpdatedAt = utcNow;
    }

    public void MarkSucceeded(string providerRefundReference, DateTime utcNow)
    {
        if (Status == RefundStatus.Succeeded) return;
        EnsureStatus(RefundStatus.Approved);
        Status = RefundStatus.Succeeded;
        ProviderRefundReference = providerRefundReference;
        ProcessedAt = utcNow;
        UpdatedAt = utcNow;
    }

    public void MarkFailed(string reason, DateTime utcNow)
    {
        if (Status is RefundStatus.Succeeded or RefundStatus.Rejected) return;
        Status = RefundStatus.Failed;
        FailureReason = reason.Length > 300 ? reason[..300] : reason;
        ProcessedAt = utcNow;
        UpdatedAt = utcNow;
    }

    /// <summary>A failed provider call can be retried by an administrator.</summary>
    public void RetryAfterFailure(DateTime utcNow)
    {
        EnsureStatus(RefundStatus.Failed);
        Status = RefundStatus.Approved;
        FailureReason = null;
        ProcessedAt = null;
        UpdatedAt = utcNow;
    }

    private void Decide(Guid adminUserId, string? note, DateTime utcNow)
    {
        if (adminUserId == Guid.Empty) throw new DomainException("Deciding administrator id is required.");
        DecidedByUserId = adminUserId;
        DecidedAt = utcNow;
        DecisionNote = string.IsNullOrWhiteSpace(note) ? null : (note.Trim().Length > 500 ? note.Trim()[..500] : note.Trim());
        UpdatedAt = utcNow;
    }

    private void EnsureStatus(RefundStatus expected)
    {
        if (Status != expected) throw new DomainException($"Refund is {Status}, expected {expected}.");
    }
}
