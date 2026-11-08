using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Domain.Payments.Entities;

/// <summary>
/// Transactional outbox: written in the SAME database transaction that marks an order Succeeded, so a paid order
/// always has a pending "deliver what was bought" message even if the process dies right after the commit. A worker
/// drains it; delivery itself is idempotent (one PaymentEntitlement per order), so a message may run twice safely.
/// </summary>
public sealed class PaymentOutboxMessage : BaseEntity
{
    public const int MaxAttempts = 10;

    private PaymentOutboxMessage() { }

    public PaymentOutboxType Type { get; private set; }
    public Guid OrderId { get; private set; }

    /// <summary>Unique: "grant:{orderId}" — one delivery message per order, however many times success is reported.</summary>
    public string DedupeKey { get; private set; } = string.Empty;
    public PaymentOutboxStatus Status { get; private set; } = PaymentOutboxStatus.Pending;
    public int Attempts { get; private set; }
    public DateTime NextAttemptAt { get; private set; }
    public string? LastError { get; private set; }
    public DateTime? ProcessedAt { get; private set; }

    public static PaymentOutboxMessage GrantEntitlement(Guid orderId, DateTime utcNow)
        => new()
        {
            Type = PaymentOutboxType.GrantEntitlement,
            OrderId = orderId,
            DedupeKey = $"grant:{orderId:N}",
            NextAttemptAt = utcNow,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };

    public void MarkProcessed(DateTime utcNow)
    {
        Status = PaymentOutboxStatus.Processed;
        ProcessedAt = utcNow;
        LastError = null;
        UpdatedAt = utcNow;
    }

    public void MarkFailed(string error, DateTime utcNow)
    {
        Attempts++;
        LastError = error.Length > 500 ? error[..500] : error;
        Status = Attempts >= MaxAttempts ? PaymentOutboxStatus.DeadLetter : PaymentOutboxStatus.Pending;
        NextAttemptAt = utcNow + PaymentWebhookEvent.BackOff(Attempts);
        UpdatedAt = utcNow;
    }
}
