using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Domain.Payments.Entities;

/// <summary>
/// What a confirmed payment delivered (a plan period, a featured placement, a listing extension). One row per
/// order — the unique OrderId is the hard guarantee that a payment is never delivered twice.
/// </summary>
public sealed class PaymentEntitlement : BaseEntity
{
    private PaymentEntitlement() { }

    public Guid OrderId { get; private set; }
    public Guid UserId { get; private set; }
    public PaymentProductType ProductType { get; private set; }
    public Guid? PlanId { get; private set; }
    public Guid? PropertyId { get; private set; }
    public EntitlementStatus Status { get; private set; } = EntitlementStatus.Pending;
    public DateTime? StartsAt { get; private set; }
    public DateTime? EndsAt { get; private set; }
    public DateTime? GrantedAt { get; private set; }
    public string? FailureReason { get; private set; }
    public DateTime? RevokedAt { get; private set; }

    public static PaymentEntitlement ForOrder(PaymentOrder order, DateTime utcNow)
        => new()
        {
            OrderId = order.Id,
            UserId = order.UserId,
            ProductType = order.ProductType,
            PlanId = order.PlanId,
            PropertyId = order.PropertyId,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };

    public void Grant(DateTime startsAt, DateTime? endsAt, DateTime utcNow)
    {
        Status = EntitlementStatus.Granted;
        StartsAt = startsAt;
        EndsAt = endsAt;
        GrantedAt = utcNow;
        FailureReason = null;
        UpdatedAt = utcNow;
    }

    public void Fail(string reason, DateTime utcNow)
    {
        Status = EntitlementStatus.Failed;
        FailureReason = reason.Length > 500 ? reason[..500] : reason;
        UpdatedAt = utcNow;
    }

    public void Revoke(DateTime utcNow)
    {
        Status = EntitlementStatus.Revoked;
        RevokedAt = utcNow;
        UpdatedAt = utcNow;
    }
}
