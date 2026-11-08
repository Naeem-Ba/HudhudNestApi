using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Payments.Entities;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Application.Tests.Payments;

[Trait("Feature", "Payments")]
public sealed class PaymentOrderStateMachineTests
{
    private static readonly DateTime Now = new(2026, 11, 8, 12, 0, 0, DateTimeKind.Utc);

    private static PaymentOrder NewOrder(decimal total = 100m, string currency = "USD", decimal rate = 1m)
        => PaymentOrder.Create(Guid.NewGuid(), PaymentProductType.PlanSubscription, "basic", null, null, "Basic plan",
            BillingInterval.Monthly, 0, currency, total, 0m, 0m, 0m, total, rate, "test", "idem-key-0001", "corr", Now.AddHours(1), Now);

    private static PaymentOrder PaidOrder(decimal total = 100m)
    {
        var o = NewOrder(total);
        o.MarkSucceeded(Now, Now);
        return o;
    }

    [Fact(DisplayName = "A new order is open and unpaid")]
    public void New_IsOpenAndUnpaid()
    {
        var o = NewOrder();
        Assert.Equal(PaymentOrderStatus.Created, o.Status);
        Assert.True(o.IsOpen);
        Assert.False(o.IsPaid);
        Assert.StartsWith("HN-20261108-", o.OrderNumber);
    }

    [Fact(DisplayName = "Success is idempotent and keeps the first paid-at time")]
    public void Success_IsIdempotent()
    {
        var o = PaidOrder();
        o.MarkSucceeded(Now.AddHours(5), Now.AddHours(5));
        Assert.Equal(PaymentOrderStatus.Succeeded, o.Status);
        Assert.Equal(Now, o.PaidAt);
    }

    [Fact(DisplayName = "A failure event after success changes nothing")]
    public void FailureAfterSuccess_Ignored()
    {
        var o = PaidOrder();
        o.MarkFailed("late", Now);
        Assert.Equal(PaymentOrderStatus.Succeeded, o.Status);
    }

    [Fact(DisplayName = "Money confirmed after the order failed, expired or was cancelled is honoured")]
    public void LateSuccess_IsHonoured()
    {
        var failed = NewOrder(); failed.MarkFailed("x", Now); failed.MarkSucceeded(Now, Now);
        var expired = NewOrder(); expired.Expire(Now); expired.MarkSucceeded(Now, Now);
        var cancelled = NewOrder(); cancelled.Cancel(Now); cancelled.MarkSucceeded(Now, Now);
        Assert.All(new[] { failed, expired, cancelled }, o => Assert.True(o.IsPaid));
    }

    [Fact(DisplayName = "A paid order cannot be cancelled or expired")]
    public void PaidOrder_CannotBeCancelled()
    {
        var o = PaidOrder();
        Assert.Throws<DomainException>(() => o.Cancel(Now));
        o.Expire(Now);
        Assert.Equal(PaymentOrderStatus.Succeeded, o.Status);
    }

    [Fact(DisplayName = "An unpaid order cannot be refunded")]
    public void Unpaid_CannotBeRefunded()
    {
        var o = NewOrder();
        Assert.Throws<DomainException>(() => o.ApplyRefund(10m, Now));
        Assert.Throws<DomainException>(() => o.MarkRefundPending(Now));
    }

    [Fact(DisplayName = "Partial refunds accumulate and the order is fully refunded at exactly the paid amount")]
    public void Refunds_Accumulate()
    {
        var o = PaidOrder(100m);
        o.ApplyRefund(30m, Now);
        Assert.Equal(PaymentOrderStatus.PartiallyRefunded, o.Status);
        Assert.Equal(70m, o.RefundableAmount);
        o.ApplyRefund(70m, Now);
        Assert.Equal(PaymentOrderStatus.Refunded, o.Status);
        Assert.Equal(0m, o.RefundableAmount);
    }

    [Fact(DisplayName = "Over-refunding is impossible")]
    public void OverRefund_Rejected()
    {
        var o = PaidOrder(100m);
        o.ApplyRefund(60m, Now);
        Assert.Throws<DomainException>(() => o.ApplyRefund(40.01m, Now));
        Assert.Throws<DomainException>(() => o.ApplyRefund(0m, Now));
        Assert.Equal(60m, o.RefundedAmount);
    }

    [Fact(DisplayName = "A fully refunded order has no way out")]
    public void Refunded_IsTerminal()
    {
        var o = PaidOrder(50m);
        o.ApplyRefund(50m, Now);
        Assert.False(o.CanTransitionTo(PaymentOrderStatus.Succeeded));
        Assert.Throws<DomainException>(() => o.MarkRefundPending(Now));
    }

    [Fact(DisplayName = "A rejected refund request returns the order to its paid state")]
    public void RejectedRefund_Restores()
    {
        var o = PaidOrder();
        o.MarkRefundPending(Now);
        o.RestoreAfterRefundOutcome(Now);
        Assert.Equal(PaymentOrderStatus.Succeeded, o.Status);

        o.ApplyRefund(10m, Now);
        o.MarkRefundPending(Now);
        o.RestoreAfterRefundOutcome(Now);
        Assert.Equal(PaymentOrderStatus.PartiallyRefunded, o.Status);
    }

    [Theory(DisplayName = "Invalid orders are rejected at creation")]
    [InlineData(0, "USD", 1)]
    [InlineData(-5, "USD", 1)]
    [InlineData(10, "US", 1)]
    [InlineData(10, "USD", 0)]
    public void InvalidOrders_Rejected(double total, string currency, double rate)
        => Assert.Throws<DomainException>(() => NewOrder((decimal)total, currency, (decimal)rate));

    [Fact(DisplayName = "Automatic renewal cannot be requested without a recorded consent")]
    public void AutoRenew_NeedsConsent()
        => Assert.Throws<DomainException>(() => PaymentOrder.Create(Guid.NewGuid(), PaymentProductType.PlanSubscription, "basic", null, null, "x",
            BillingInterval.Monthly, 0, "USD", 10m, 0m, 0m, 0m, 10m, 1m, "test", "idem-key-0002", "corr", Now.AddHours(1), Now, autoRenewRequested: true));

    [Fact(DisplayName = "The USD equivalent is frozen with the order")]
    public void UsdEquivalent_Frozen()
    {
        var o = NewOrder(total: 13400m, currency: "SYP", rate: 134m);
        Assert.Equal(100m, o.TotalAmountUsd);
    }
}
