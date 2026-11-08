using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Domain.Payments.Entities;

/// <summary>
/// Append-only financial audit trail. Every state change of an order, refund, subscription or provider setting
/// writes one row. A database trigger rejects UPDATE and DELETE on this table, so the history cannot be rewritten
/// through the application either. Contains no secrets and no card data.
/// </summary>
public sealed class PaymentAuditLog
{
    private PaymentAuditLog() { }

    public Guid Id { get; private set; } = Guid.NewGuid();
    public DateTime OccurredAt { get; private set; }
    public PaymentActorType ActorType { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public string Action { get; private set; } = string.Empty;
    public Guid? OrderId { get; private set; }
    public Guid? RefundId { get; private set; }
    public Guid? SubscriptionId { get; private set; }

    /// <summary>Small JSON document with the before/after facts. Never raw provider payloads or secrets.</summary>
    public string? Details { get; private set; }
    public string? CorrelationId { get; private set; }

    public static PaymentAuditLog Record(
        PaymentActorType actorType, Guid? actorUserId, string action, Guid? orderId, Guid? refundId,
        Guid? subscriptionId, string? details, string? correlationId, DateTime utcNow)
        => new()
        {
            OccurredAt = utcNow,
            ActorType = actorType,
            ActorUserId = actorUserId,
            Action = action.Length > 80 ? action[..80] : action,
            OrderId = orderId,
            RefundId = refundId,
            SubscriptionId = subscriptionId,
            Details = details is { Length: > 4000 } ? details[..4000] : details,
            CorrelationId = correlationId,
        };
}
