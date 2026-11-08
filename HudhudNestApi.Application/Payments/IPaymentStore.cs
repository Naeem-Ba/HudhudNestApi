using HudhudNestApi.Domain.Payments.Entities;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Application.Payments;

/// <summary>
/// Persistence for the payment aggregates. SaveChanges / transactions / advisory locks stay on IUnitOfWork, exactly like
/// every other repository here. Insert helpers that can lose a unique-index race return the winner instead of throwing.
/// </summary>
public interface IPaymentStore
{
    /// <summary>Forgets every tracked, unsaved change. Called after a rolled-back transaction so its half-applied state is never saved by a later call.</summary>
    void ResetChangeTracking();

    // ── orders ──────────────────────────────────────────────────────────────────────────────────
    Task<PaymentOrder?> GetOrderAsync(Guid id, CancellationToken ct = default);
    Task<PaymentOrder?> GetOrderForUserAsync(Guid id, Guid userId, CancellationToken ct = default);
    Task<PaymentOrder?> GetOrderByIdempotencyKeyAsync(Guid userId, string idempotencyKey, CancellationToken ct = default);
    Task<PaymentOrder?> GetOrderByProviderReferenceAsync(string providerCode, string providerReference, CancellationToken ct = default);
    Task<(PaymentOrder Order, bool Created)> InsertOrderAsync(PaymentOrder order, CancellationToken ct = default);
    Task<IReadOnlyList<PaymentOrder>> GetUserOrdersAsync(Guid userId, int skip, int take, CancellationToken ct = default);
    Task<int> CountUserOrdersAsync(Guid userId, CancellationToken ct = default);
    Task<int> CountOpenOrdersAsync(Guid userId, DateTime utcNow, CancellationToken ct = default);

    /// <summary>Open orders whose ExpiresAt has passed (to expire), or that have waited longer than <paramref name="staleBefore"/> (to reconcile).</summary>
    Task<IReadOnlyList<PaymentOrder>> GetOpenOrdersCreatedBeforeAsync(DateTime createdBefore, int take, CancellationToken ct = default);

    /// <summary>Succeeded orders without a delivered entitlement and without a pending outbox row (safety net).</summary>
    Task<IReadOnlyList<Guid>> GetPaidOrdersMissingOutboxAsync(int take, CancellationToken ct = default);

    // ── provider transactions ───────────────────────────────────────────────────────────────────
    void AddTransaction(PaymentTransaction transaction);
    Task<PaymentTransaction?> GetChargeForOrderAsync(Guid orderId, CancellationToken ct = default);
    Task<PaymentTransaction?> GetTransactionAsync(string providerCode, string providerReference, CancellationToken ct = default);
    Task<IReadOnlyList<PaymentTransaction>> GetTransactionsForOrderAsync(Guid orderId, CancellationToken ct = default);

    // ── refunds ─────────────────────────────────────────────────────────────────────────────────
    Task<PaymentRefund?> GetRefundAsync(Guid id, CancellationToken ct = default);
    Task<PaymentRefund?> GetRefundByIdempotencyKeyAsync(string key, CancellationToken ct = default);
    Task<PaymentRefund?> GetRefundByProviderReferenceAsync(string providerRefundReference, CancellationToken ct = default);
    Task<IReadOnlyList<PaymentRefund>> GetRefundsForOrderAsync(Guid orderId, CancellationToken ct = default);
    Task<IReadOnlyList<PaymentRefund>> GetRefundsForUserAsync(Guid userId, CancellationToken ct = default);
    void AddRefund(PaymentRefund refund);

    // ── webhooks ────────────────────────────────────────────────────────────────────────────────
    Task<PaymentWebhookEvent?> GetWebhookEventAsync(Guid id, CancellationToken ct = default);
    Task<(PaymentWebhookEvent Event, bool Created)> InsertOrGetWebhookEventAsync(PaymentWebhookEvent evt, CancellationToken ct = default);
    Task<IReadOnlyList<PaymentWebhookEvent>> GetDueWebhookEventsAsync(DateTime utcNow, int take, CancellationToken ct = default);

    // ── outbox / entitlements ───────────────────────────────────────────────────────────────────
    void AddOutbox(PaymentOutboxMessage message);
    Task<PaymentOutboxMessage?> GetOutboxForOrderAsync(Guid orderId, CancellationToken ct = default);
    Task<bool> OutboxExistsAsync(string dedupeKey, CancellationToken ct = default);
    Task<IReadOnlyList<PaymentOutboxMessage>> GetDueOutboxAsync(DateTime utcNow, int take, CancellationToken ct = default);
    Task<PaymentEntitlement?> GetEntitlementForOrderAsync(Guid orderId, CancellationToken ct = default);
    void AddEntitlement(PaymentEntitlement entitlement);

    // ── subscriptions ───────────────────────────────────────────────────────────────────────────
    Task<PaymentSubscription?> GetLiveSubscriptionForUserAsync(Guid userId, CancellationToken ct = default);
    Task<PaymentSubscription?> GetSubscriptionAsync(Guid id, CancellationToken ct = default);
    void AddSubscription(PaymentSubscription subscription);
    Task<IReadOnlyList<PaymentSubscription>> GetSubscriptionsDueForRenewalAsync(DateTime utcNow, int take, CancellationToken ct = default);
    Task<IReadOnlyList<PaymentSubscription>> GetSubscriptionsPastPeriodEndAsync(DateTime utcNow, int take, CancellationToken ct = default);
    Task<IReadOnlyList<PaymentSubscription>> GetSubscriptionsEndingBetweenAsync(DateTime from, DateTime to, int take, CancellationToken ct = default);

    // ── invoices ────────────────────────────────────────────────────────────────────────────────
    Task<string> NextInvoiceNumberAsync(PaymentInvoiceKind kind, CancellationToken ct = default);
    void AddInvoice(PaymentInvoice invoice);
    Task<PaymentInvoice?> GetInvoiceForOrderAsync(Guid orderId, CancellationToken ct = default);
    Task<PaymentInvoice?> GetInvoiceAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<PaymentInvoice>> GetInvoicesForUserAsync(Guid userId, CancellationToken ct = default);

    // ── audit / provider settings ───────────────────────────────────────────────────────────────
    void AddAudit(PaymentAuditLog entry);
    Task<IReadOnlyList<PaymentProviderSetting>> GetProviderSettingsAsync(CancellationToken ct = default);
    Task<PaymentProviderSetting?> GetProviderSettingAsync(string code, CancellationToken ct = default);
    void AddProviderSetting(PaymentProviderSetting setting);
}
