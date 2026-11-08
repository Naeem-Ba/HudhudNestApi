using Microsoft.EntityFrameworkCore;
using Npgsql;
using HudhudNestApi.Application.Payments;
using HudhudNestApi.Domain.Payments.Entities;
using HudhudNestApi.Domain.Payments.Enums;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Payments;

/// <summary>
/// EF Core implementation of <see cref="IPaymentStore"/>. Reads that feed a change are tracked; reads that only
/// display are not. The two insert helpers that can lose a unique-index race save immediately and hand back the winner.
/// </summary>
public sealed class PaymentStore : IPaymentStore
{
    private static readonly PaymentOrderStatus[] OpenStatuses =
        [PaymentOrderStatus.Created, PaymentOrderStatus.Pending, PaymentOrderStatus.Processing];

    private readonly AppDbContext _db;

    public PaymentStore(AppDbContext db) => _db = db;

    public void ResetChangeTracking() => _db.ChangeTracker.Clear();

    // ── orders ──────────────────────────────────────────────────────────────────────────────────
    public Task<PaymentOrder?> GetOrderAsync(Guid id, CancellationToken ct = default)
        => _db.PaymentOrders.FirstOrDefaultAsync(o => o.Id == id, ct);

    public Task<PaymentOrder?> GetOrderForUserAsync(Guid id, Guid userId, CancellationToken ct = default)
        => _db.PaymentOrders.FirstOrDefaultAsync(o => o.Id == id && o.UserId == userId, ct);

    public Task<PaymentOrder?> GetOrderByIdempotencyKeyAsync(Guid userId, string idempotencyKey, CancellationToken ct = default)
        => _db.PaymentOrders.FirstOrDefaultAsync(o => o.UserId == userId && o.IdempotencyKey == idempotencyKey, ct);

    public async Task<PaymentOrder?> GetOrderByProviderReferenceAsync(string providerCode, string providerReference, CancellationToken ct = default)
    {
        var orderId = await _db.PaymentTransactions.AsNoTracking()
            .Where(t => t.ProviderCode == providerCode && t.ProviderReference == providerReference)
            .Select(t => (Guid?)t.OrderId)
            .FirstOrDefaultAsync(ct);
        return orderId is null ? null : await _db.PaymentOrders.FirstOrDefaultAsync(o => o.Id == orderId, ct);
    }

    public async Task<(PaymentOrder Order, bool Created)> InsertOrderAsync(PaymentOrder order, CancellationToken ct = default)
    {
        _db.PaymentOrders.Add(order);
        try
        {
            await _db.SaveChangesAsync(ct);
            return (order, true);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            _db.Entry(order).State = EntityState.Detached;
            var winner = await GetOrderByIdempotencyKeyAsync(order.UserId, order.IdempotencyKey, ct);
            if (winner is null) throw; // a different unique index (e.g. the order number) — not the idempotency race
            return (winner, false);
        }
    }

    public async Task<IReadOnlyList<PaymentOrder>> GetUserOrdersAsync(Guid userId, int skip, int take, CancellationToken ct = default)
        => await _db.PaymentOrders.AsNoTracking()
            .Where(o => o.UserId == userId)
            .OrderByDescending(o => o.CreatedAt)
            .Skip(skip).Take(take)
            .ToListAsync(ct);

    public Task<int> CountUserOrdersAsync(Guid userId, CancellationToken ct = default)
        => _db.PaymentOrders.CountAsync(o => o.UserId == userId, ct);

    public Task<int> CountOpenOrdersAsync(Guid userId, DateTime utcNow, CancellationToken ct = default)
        => _db.PaymentOrders.CountAsync(o => o.UserId == userId && OpenStatuses.Contains(o.Status) && o.ExpiresAt > utcNow, ct);

    public async Task<IReadOnlyList<PaymentOrder>> GetOpenOrdersCreatedBeforeAsync(DateTime createdBefore, int take, CancellationToken ct = default)
        => await _db.PaymentOrders.AsNoTracking()
            .Where(o => OpenStatuses.Contains(o.Status) && o.CreatedAt <= createdBefore)
            .OrderBy(o => o.CreatedAt)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> GetPaidOrdersMissingOutboxAsync(int take, CancellationToken ct = default)
        => await _db.PaymentOrders.AsNoTracking()
            .Where(o => o.Status == PaymentOrderStatus.Succeeded
                        && !_db.PaymentEntitlements.Any(e => e.OrderId == o.Id)
                        && !_db.PaymentOutbox.Any(m => m.OrderId == o.Id))
            .OrderBy(o => o.PaidAt)
            .Select(o => o.Id)
            .Take(take)
            .ToListAsync(ct);

    // ── provider transactions ───────────────────────────────────────────────────────────────────
    public void AddTransaction(PaymentTransaction transaction) => _db.PaymentTransactions.Add(transaction);

    public Task<PaymentTransaction?> GetChargeForOrderAsync(Guid orderId, CancellationToken ct = default)
        => _db.PaymentTransactions
            .Where(t => t.OrderId == orderId && t.Kind == PaymentTransactionKind.Charge)
            .OrderByDescending(t => t.CreatedAt)
            .FirstOrDefaultAsync(ct);

    public Task<PaymentTransaction?> GetTransactionAsync(string providerCode, string providerReference, CancellationToken ct = default)
        => _db.PaymentTransactions.FirstOrDefaultAsync(t => t.ProviderCode == providerCode && t.ProviderReference == providerReference, ct);

    public async Task<IReadOnlyList<PaymentTransaction>> GetTransactionsForOrderAsync(Guid orderId, CancellationToken ct = default)
        => await _db.PaymentTransactions.AsNoTracking().Where(t => t.OrderId == orderId).OrderBy(t => t.CreatedAt).ToListAsync(ct);

    // ── refunds ─────────────────────────────────────────────────────────────────────────────────
    public Task<PaymentRefund?> GetRefundAsync(Guid id, CancellationToken ct = default)
        => _db.PaymentRefunds.FirstOrDefaultAsync(r => r.Id == id, ct);

    public Task<PaymentRefund?> GetRefundByIdempotencyKeyAsync(string key, CancellationToken ct = default)
        => _db.PaymentRefunds.FirstOrDefaultAsync(r => r.IdempotencyKey == key, ct);

    public Task<PaymentRefund?> GetRefundByProviderReferenceAsync(string providerRefundReference, CancellationToken ct = default)
        => _db.PaymentRefunds.FirstOrDefaultAsync(r => r.ProviderRefundReference == providerRefundReference, ct);

    public async Task<IReadOnlyList<PaymentRefund>> GetRefundsForOrderAsync(Guid orderId, CancellationToken ct = default)
        => await _db.PaymentRefunds.Where(r => r.OrderId == orderId).OrderBy(r => r.CreatedAt).ToListAsync(ct);

    public async Task<IReadOnlyList<PaymentRefund>> GetRefundsForUserAsync(Guid userId, CancellationToken ct = default)
        => await _db.PaymentRefunds.AsNoTracking()
            .Where(r => _db.PaymentOrders.Any(o => o.Id == r.OrderId && o.UserId == userId))
            .OrderByDescending(r => r.CreatedAt)
            .Take(200)
            .ToListAsync(ct);

    public void AddRefund(PaymentRefund refund) => _db.PaymentRefunds.Add(refund);

    // ── webhooks ────────────────────────────────────────────────────────────────────────────────
    public Task<PaymentWebhookEvent?> GetWebhookEventAsync(Guid id, CancellationToken ct = default)
        => _db.PaymentWebhookEvents.FirstOrDefaultAsync(e => e.Id == id, ct);

    public async Task<(PaymentWebhookEvent Event, bool Created)> InsertOrGetWebhookEventAsync(PaymentWebhookEvent evt, CancellationToken ct = default)
    {
        var existing = await _db.PaymentWebhookEvents.FirstOrDefaultAsync(e => e.ProviderCode == evt.ProviderCode && e.ProviderEventId == evt.ProviderEventId, ct);
        if (existing is not null) return (existing, false);

        _db.PaymentWebhookEvents.Add(evt);
        try
        {
            await _db.SaveChangesAsync(ct);
            return (evt, true);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // Two deliveries of the same event raced; the other one stored it first.
            _db.Entry(evt).State = EntityState.Detached;
            var winner = await _db.PaymentWebhookEvents.FirstOrDefaultAsync(e => e.ProviderCode == evt.ProviderCode && e.ProviderEventId == evt.ProviderEventId, ct);
            if (winner is null) throw;
            return (winner, false);
        }
    }

    public async Task<IReadOnlyList<PaymentWebhookEvent>> GetDueWebhookEventsAsync(DateTime utcNow, int take, CancellationToken ct = default)
        => await _db.PaymentWebhookEvents.AsNoTracking()
            .Where(e => (e.Status == WebhookEventStatus.Received || e.Status == WebhookEventStatus.Failed) && e.NextAttemptAt <= utcNow)
            .OrderBy(e => e.NextAttemptAt)
            .Take(take)
            .ToListAsync(ct);

    // ── outbox / entitlements ───────────────────────────────────────────────────────────────────
    public void AddOutbox(PaymentOutboxMessage message) => _db.PaymentOutbox.Add(message);

    public Task<PaymentOutboxMessage?> GetOutboxForOrderAsync(Guid orderId, CancellationToken ct = default)
        => _db.PaymentOutbox.FirstOrDefaultAsync(m => m.OrderId == orderId, ct);

    public Task<bool> OutboxExistsAsync(string dedupeKey, CancellationToken ct = default)
        => _db.PaymentOutbox.AnyAsync(m => m.DedupeKey == dedupeKey, ct);

    public async Task<IReadOnlyList<PaymentOutboxMessage>> GetDueOutboxAsync(DateTime utcNow, int take, CancellationToken ct = default)
        => await _db.PaymentOutbox.AsNoTracking()
            .Where(m => m.Status == PaymentOutboxStatus.Pending && m.NextAttemptAt <= utcNow)
            .OrderBy(m => m.NextAttemptAt)
            .Take(take)
            .ToListAsync(ct);

    public Task<PaymentEntitlement?> GetEntitlementForOrderAsync(Guid orderId, CancellationToken ct = default)
        => _db.PaymentEntitlements.FirstOrDefaultAsync(e => e.OrderId == orderId, ct);

    public void AddEntitlement(PaymentEntitlement entitlement) => _db.PaymentEntitlements.Add(entitlement);

    // ── subscriptions ───────────────────────────────────────────────────────────────────────────
    public Task<PaymentSubscription?> GetLiveSubscriptionForUserAsync(Guid userId, CancellationToken ct = default)
        => _db.PaymentSubscriptions.FirstOrDefaultAsync(
            s => s.UserId == userId && (s.Status == PaymentSubscriptionStatus.Active || s.Status == PaymentSubscriptionStatus.PastDue), ct);

    public Task<PaymentSubscription?> GetSubscriptionAsync(Guid id, CancellationToken ct = default)
        => _db.PaymentSubscriptions.FirstOrDefaultAsync(s => s.Id == id, ct);

    public void AddSubscription(PaymentSubscription subscription) => _db.PaymentSubscriptions.Add(subscription);

    public async Task<IReadOnlyList<PaymentSubscription>> GetSubscriptionsDueForRenewalAsync(DateTime utcNow, int take, CancellationToken ct = default)
        => await _db.PaymentSubscriptions.AsNoTracking()
            .Where(s => (s.Status == PaymentSubscriptionStatus.Active || s.Status == PaymentSubscriptionStatus.PastDue)
                        && s.AutoRenew
                        && s.RenewalAuthorization == RenewalAuthorizationStatus.Authorized
                        && !s.CancelAtPeriodEnd
                        && s.NextRenewalAttemptAt != null && s.NextRenewalAttemptAt <= utcNow)
            .OrderBy(s => s.NextRenewalAttemptAt)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<PaymentSubscription>> GetSubscriptionsPastPeriodEndAsync(DateTime utcNow, int take, CancellationToken ct = default)
        => await _db.PaymentSubscriptions.AsNoTracking()
            .Where(s => (s.Status == PaymentSubscriptionStatus.Active && s.CurrentPeriodEnd <= utcNow)
                        || (s.Status == PaymentSubscriptionStatus.PastDue && s.GraceEndsAt != null && s.GraceEndsAt <= utcNow))
            .OrderBy(s => s.CurrentPeriodEnd)
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<PaymentSubscription>> GetSubscriptionsEndingBetweenAsync(DateTime from, DateTime to, int take, CancellationToken ct = default)
        => await _db.PaymentSubscriptions.AsNoTracking()
            .Where(s => s.Status == PaymentSubscriptionStatus.Active && s.CurrentPeriodEnd > from && s.CurrentPeriodEnd <= to)
            .OrderBy(s => s.CurrentPeriodEnd)
            .Take(take)
            .ToListAsync(ct);

    // ── invoices ────────────────────────────────────────────────────────────────────────────────
    /// <summary>
    /// Gapless numbering: the counter row is incremented by one atomic upsert INSIDE the issuing transaction. If that
    /// transaction rolls back the increment rolls back with it, so no number is ever skipped; concurrent issuers queue
    /// on the row lock (invoice volume is tiny, so the contention is irrelevant).
    /// </summary>
    public async Task<string> NextInvoiceNumberAsync(PaymentInvoiceKind kind, CancellationToken ct = default)
    {
        var year = DateTime.UtcNow.Year;
        var prefix = kind == PaymentInvoiceKind.CreditNote ? "CN" : "INV";
        var key = $"{prefix}-{year}";

        // ToListAsync, not SingleAsync: INSERT ... RETURNING is non-composable SQL and EF refuses to wrap it in another query.
        var rows = await _db.Database
            .SqlQuery<long>($"""
                INSERT INTO "PaymentNumberCounters" ("Key", "LastValue") VALUES ({key}, 1)
                ON CONFLICT ("Key") DO UPDATE SET "LastValue" = "PaymentNumberCounters"."LastValue" + 1
                RETURNING "LastValue" AS "Value"
                """)
            .ToListAsync(ct);

        return $"{key}-{rows.Single():D6}";
    }

    public void AddInvoice(PaymentInvoice invoice) => _db.PaymentInvoices.Add(invoice);

    public Task<PaymentInvoice?> GetInvoiceForOrderAsync(Guid orderId, CancellationToken ct = default)
        => _db.PaymentInvoices.FirstOrDefaultAsync(i => i.OrderId == orderId && i.Kind == PaymentInvoiceKind.Invoice, ct);

    public Task<PaymentInvoice?> GetInvoiceAsync(Guid id, CancellationToken ct = default)
        => _db.PaymentInvoices.FirstOrDefaultAsync(i => i.Id == id, ct);

    public async Task<IReadOnlyList<PaymentInvoice>> GetInvoicesForUserAsync(Guid userId, CancellationToken ct = default)
        => await _db.PaymentInvoices.AsNoTracking().Where(i => i.UserId == userId).OrderByDescending(i => i.IssuedAt).Take(200).ToListAsync(ct);

    // ── audit / provider settings ───────────────────────────────────────────────────────────────
    public void AddAudit(PaymentAuditLog entry) => _db.PaymentAuditLogs.Add(entry);

    public async Task<IReadOnlyList<PaymentProviderSetting>> GetProviderSettingsAsync(CancellationToken ct = default)
        => await _db.PaymentProviderSettings.AsNoTracking().ToListAsync(ct);

    public Task<PaymentProviderSetting?> GetProviderSettingAsync(string code, CancellationToken ct = default)
        => _db.PaymentProviderSettings.FirstOrDefaultAsync(s => s.Code == code.ToLower(), ct);

    public void AddProviderSetting(PaymentProviderSetting setting) => _db.PaymentProviderSettings.Add(setting);

    private static bool IsUniqueViolation(DbUpdateException ex)
        => ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
}
