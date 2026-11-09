using System.Text.Json;
using HudhudNestApi.Domain.Payments.Entities;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Application.Payments.Services;

/// <summary>Stable action names for PaymentAuditLogs. Strings (not an enum) so a new action never needs a migration.</summary>
public static class PaymentAuditActions
{
    public const string OrderCreated = "order.created";
    public const string OrderCheckoutOpened = "order.checkout_opened";
    public const string OrderProviderFailed = "order.provider_failed";
    public const string OrderStatusChanged = "order.status_changed";
    public const string OrderCancelled = "order.cancelled";
    public const string OrderExpired = "order.expired";
    public const string OrderSucceeded = "order.succeeded";
    public const string OrderAmountMismatch = "order.amount_mismatch";
    public const string WebhookProcessed = "webhook.processed";
    public const string WebhookFailed = "webhook.failed";
    public const string WebhookReprocessRequested = "webhook.reprocess_requested";
    public const string EntitlementGranted = "entitlement.granted";
    public const string EntitlementFailed = "entitlement.failed";
    public const string RefundRequested = "refund.requested";
    public const string RefundApproved = "refund.approved";
    public const string RefundRejected = "refund.rejected";
    public const string RefundSucceeded = "refund.succeeded";
    public const string RefundFailed = "refund.failed";
    public const string SubscriptionStarted = "subscription.started";
    public const string SubscriptionRenewed = "subscription.renewed";
    public const string SubscriptionRenewalFailed = "subscription.renewal_failed";
    public const string SubscriptionCancelRequested = "subscription.cancel_requested";
    public const string SubscriptionResumed = "subscription.resumed";
    public const string SubscriptionPlanChangeScheduled = "subscription.plan_change_scheduled";
    public const string SubscriptionPlanChangeApplied = "subscription.plan_change_applied";
    public const string SubscriptionExpired = "subscription.expired";
    public const string SubscriptionConsentRecorded = "subscription.consent_recorded";
    public const string ProviderConfigured = "provider.configured";
    public const string ManualReviewNote = "order.manual_review_note";
    public const string ReconciliationChecked = "order.reconciliation_checked";
}

/// <summary>Adds one append-only audit row to the current unit of work (saved with whatever the caller saves).</summary>
public sealed class PaymentAuditWriter
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly IPaymentStore _store;
    private readonly TimeProvider _clock;

    public PaymentAuditWriter(IPaymentStore store, TimeProvider clock)
    {
        _store = store;
        _clock = clock;
    }

    public void Write(
        PaymentActorType actor, Guid? actorUserId, string action,
        Guid? orderId = null, Guid? refundId = null, Guid? subscriptionId = null,
        object? details = null, string? correlationId = null)
    {
        _store.AddAudit(PaymentAuditLog.Record(
            actor, actorUserId, action, orderId, refundId, subscriptionId,
            details is null ? null : JsonSerializer.Serialize(details, Json),
            correlationId, _clock.GetUtcNow().UtcDateTime));
    }
}
