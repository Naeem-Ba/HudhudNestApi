using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Payments.Dtos;
using HudhudNestApi.Application.Payments.Providers;
using HudhudNestApi.Application.Plans.Services;
using HudhudNestApi.Application.Users;
using HudhudNestApi.Application.Users.Interfaces;
using HudhudNestApi.Domain.Payments.Entities;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Application.Payments.Services;

public sealed record LifecycleSummary(int Processed, int Failed);

public enum ReconcileOutcome
{
    NotFound,
    AlreadyFinal,
    Resolved,
    StillPending,
    ProviderUnavailable,
}

public interface IPaymentLifecycleService
{
    /// <summary>Delivers what paid orders bought, from the outbox. Retries failures with a back-off.</summary>
    Task<LifecycleSummary> DrainOutboxAsync(int take, CancellationToken ct = default);

    /// <summary>Asks providers about open orders, applies what they answer, and expires orders nobody paid.</summary>
    Task<ReconciliationResultDto> ReconcileOrdersAsync(int take, CancellationToken ct = default);

    /// <summary>Asks the provider about one order and applies the answer (admin "re-sync"). Never marks anything paid without provider proof.</summary>
    Task<ReconcileOutcome> ReconcileOrderAsync(Guid orderId, CancellationToken ct = default);

    /// <summary>Safety net: a paid order must always have either a delivered entitlement or a pending outbox message.</summary>
    Task<int> RepairMissingOutboxAsync(int take, CancellationToken ct = default);

    /// <summary>Charges due automatic renewals (only subscriptions with a documented authorization).</summary>
    Task<LifecycleSummary> ProcessRenewalsAsync(int take, CancellationToken ct = default);

    /// <summary>Moves subscriptions whose period (or grace window) ended to their final state.</summary>
    Task<LifecycleSummary> FinalizeSubscriptionsAsync(int take, CancellationToken ct = default);
}

public sealed class PaymentLifecycleService : IPaymentLifecycleService
{
    private static readonly TimeSpan ReconcileAfter = TimeSpan.FromMinutes(10);

    private readonly IPaymentStore _store;
    private readonly IUnitOfWork _uow;
    private readonly IPaymentProviderRegistry _registry;
    private readonly IPaymentFulfilmentService _fulfilment;
    private readonly IPaymentSettlementService _settlement;
    private readonly IPaymentPricingService _pricing;
    private readonly IUserAccountRepository _accounts;
    private readonly PaymentAuditWriter _audit;
    private readonly BillingNotifier _billing;
    private readonly TimeProvider _clock;
    private readonly ILogger<PaymentLifecycleService> _logger;

    public PaymentLifecycleService(
        IPaymentStore store, IUnitOfWork uow, IPaymentProviderRegistry registry, IPaymentFulfilmentService fulfilment,
        IPaymentSettlementService settlement, IPaymentPricingService pricing, IUserAccountRepository accounts,
        PaymentAuditWriter audit, BillingNotifier billing, TimeProvider clock, ILogger<PaymentLifecycleService> logger)
    {
        _store = store; _uow = uow; _registry = registry; _fulfilment = fulfilment; _settlement = settlement; _pricing = pricing;
        _accounts = accounts; _audit = audit; _billing = billing; _clock = clock; _logger = logger;
    }

    // ── outbox ──────────────────────────────────────────────────────────────────────────────────
    public async Task<LifecycleSummary> DrainOutboxAsync(int take, CancellationToken ct = default)
    {
        var due = await _store.GetDueOutboxAsync(_clock.GetUtcNow().UtcDateTime, take, ct);
        int ok = 0, bad = 0;
        foreach (var message in due)
        {
            var messageId = message.Id;
            var orderId = message.OrderId;
            try
            {
                var result = await _fulfilment.FulfilAsync(orderId, ct);
                var fresh = await _store.GetOutboxForOrderAsync(orderId, ct);
                if (fresh is { Status: PaymentOutboxStatus.Pending } && result != FulfilmentResult.NotPaid)
                {
                    fresh.MarkProcessed(_clock.GetUtcNow().UtcDateTime);
                    await _uow.SaveChangesAsync(ct);
                }
                ok++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                bad++;
                _logger.LogError(ex, "Delivery from the outbox failed. OrderId={OrderId}, MessageId={MessageId}", orderId, messageId);
                _store.ResetChangeTracking();
                var fresh = await _store.GetOutboxForOrderAsync(orderId, ct);
                fresh?.MarkFailed(ex.GetType().Name + ": " + ex.Message, _clock.GetUtcNow().UtcDateTime);
                await _uow.SaveChangesAsync(ct);
            }
        }
        return new LifecycleSummary(ok, bad);
    }

    public async Task<int> RepairMissingOutboxAsync(int take, CancellationToken ct = default)
    {
        var ids = await _store.GetPaidOrdersMissingOutboxAsync(take, ct);
        var now = _clock.GetUtcNow().UtcDateTime;
        foreach (var id in ids) _store.AddOutbox(PaymentOutboxMessage.GrantEntitlement(id, now));
        if (ids.Count > 0)
        {
            _logger.LogWarning("Repaired {Count} paid orders that had no delivery message.", ids.Count);
            await _uow.SaveChangesAsync(ct);
        }
        return ids.Count;
    }

    // ── reconciliation ──────────────────────────────────────────────────────────────────────────
    public async Task<ReconciliationResultDto> ReconcileOrdersAsync(int take, CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var open = await _store.GetOpenOrdersCreatedBeforeAsync(now - ReconcileAfter, take, ct);
        int checkedCount = 0, resolved = 0, stillPending = 0, failed = 0;

        foreach (var order in open)
        {
            checkedCount++;
            var orderId = order.Id;
            try
            {
                switch (await ReconcileOneAsync(orderId, now, ct))
                {
                    case ReconcileOutcome.Resolved: resolved++; break;
                    case ReconcileOutcome.StillPending: stillPending++; break;
                    case ReconcileOutcome.ProviderUnavailable: failed++; break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                _store.ResetChangeTracking();
                _logger.LogError(ex, "Reconciling an order failed. OrderId={OrderId}", orderId);
            }
        }

        return new ReconciliationResultDto(checkedCount, resolved, stillPending, failed);
    }

    public async Task<ReconcileOutcome> ReconcileOrderAsync(Guid orderId, CancellationToken ct = default)
    {
        try
        {
            return await ReconcileOneAsync(orderId, _clock.GetUtcNow().UtcDateTime, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _store.ResetChangeTracking();
            _logger.LogError(ex, "Reconciling an order failed. OrderId={OrderId}", orderId);
            return ReconcileOutcome.ProviderUnavailable;
        }
    }

    private async Task<ReconcileOutcome> ReconcileOneAsync(Guid orderId, DateTime now, CancellationToken ct)
    {
        var order = await _store.GetOrderAsync(orderId, ct);
        if (order is null) return ReconcileOutcome.NotFound;
        if (!order.IsOpen) return ReconcileOutcome.AlreadyFinal;

        var charge = await _store.GetChargeForOrderAsync(orderId, ct);
        var provider = order.ProviderCode is null ? null : _registry.Find(order.ProviderCode);
        var settled = false;

        if (charge is not null && provider is not null)
        {
            var status = await provider.GetPaymentStatusAsync(charge.ProviderReference, ct);
            if (status.Succeeded && status.Value is { } s && s.Kind is not (PaymentEventKind.Unknown or PaymentEventKind.PaymentPending))
            {
                var outcome = await _settlement.ApplyChargeOutcomeAsync(orderId, new SettlementInput(
                    s.Kind, provider.Code, s.ProviderReference, s.ProviderPaymentId, s.Amount, s.CurrencyCode, s.RawStatus,
                    s.FailureCode, null, s.OccurredAt ?? now, PaymentActorType.System, "reconciliation"), null, ct);
                settled = outcome is SettlementResult.Applied or SettlementResult.AlreadyApplied;
            }
            else if (!status.Succeeded && status.IsTransient)
            {
                return ReconcileOutcome.ProviderUnavailable; // provider is down: leave the order exactly as it is
            }
        }

        if (settled) return ReconcileOutcome.Resolved;

        if (order.ExpiresAt <= now)
        {
            await ExpireAsync(orderId, ct);
            return ReconcileOutcome.Resolved;
        }
        return ReconcileOutcome.StillPending;
    }

    private async Task ExpireAsync(Guid orderId, CancellationToken ct)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        await _uow.BeginTransactionAsync(ct);
        try
        {
            await _uow.AcquireAdvisoryLockAsync(PaymentLocks.ForOrder(orderId), ct);
            var order = await _store.GetOrderAsync(orderId, ct);
            if (order is { IsOpen: true } && !order.IsPaid)
            {
                order.Expire(now);
                (await _store.GetChargeForOrderAsync(orderId, ct))?.Update(PaymentTransactionStatus.Cancelled, "expired", null, null, now);
                _audit.Write(PaymentActorType.System, null, PaymentAuditActions.OrderExpired, orderId, null, null, null, order.CorrelationId);
                await _uow.SaveChangesAsync(ct);
            }
            await _uow.CommitTransactionAsync(ct);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }
    }

    // ── renewals ────────────────────────────────────────────────────────────────────────────────
    public async Task<LifecycleSummary> ProcessRenewalsAsync(int take, CancellationToken ct = default)
    {
        var due = await _store.GetSubscriptionsDueForRenewalAsync(_clock.GetUtcNow().UtcDateTime, take, ct);
        int ok = 0, bad = 0;
        foreach (var sub in due)
        {
            var id = sub.Id;
            try
            {
                if (await RenewOneAsync(id, ct)) ok++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                bad++;
                _store.ResetChangeTracking();
                _logger.LogError(ex, "Renewal failed unexpectedly. SubscriptionId={SubscriptionId}", id);
            }
        }
        return new LifecycleSummary(ok, bad);
    }

    private async Task<bool> RenewOneAsync(Guid subscriptionId, CancellationToken ct)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        PaymentSubscription sub;
        PaymentOrder? order = null;
        IRecurringPaymentProvider? provider = null;
        PricedProduct? price = null;
        string? declineReason = null;

        await _uow.BeginTransactionAsync(ct);
        try
        {
            sub = await _store.GetSubscriptionAsync(subscriptionId, ct) ?? throw new NotFoundException("Subscription not found.");
            await _uow.AcquireAdvisoryLockAsync(UserSubscriptionLock.ForUser(sub.UserId), ct);
            sub = await _store.GetSubscriptionAsync(subscriptionId, ct) ?? sub;

            if (!sub.IsLive || !sub.AutoRenew || sub.RenewalAuthorization != RenewalAuthorizationStatus.Authorized || sub.CancelAtPeriodEnd)
            {
                sub.RevokeRenewal(now);
                await _uow.SaveChangesAsync(ct);
                await _uow.CommitTransactionAsync(ct);
                return true;
            }

            // The period was already extended since this attempt was scheduled (a manual payment, an earlier retry).
            if (sub.CurrentPeriodEnd > now.AddDays(2) && sub.Status == PaymentSubscriptionStatus.Active)
            {
                sub.ScheduleFirstRenewal(now);
                await _uow.SaveChangesAsync(ct);
                await _uow.CommitTransactionAsync(ct);
                return true;
            }

            provider = sub.ConsentProviderCode is { Length: > 0 } code ? _registry.Find(code) as IRecurringPaymentProvider : null;
            var tier = sub.PendingPlanTier ?? sub.PlanTier;

            if (provider is null || string.IsNullOrEmpty(sub.ConsentPaymentMethodRef))
            {
                declineReason = "no_recurring_provider";
            }
            else
            {
                try
                {
                    price = await _pricing.QuotePlanRenewalAsync(sub.UserId, tier, sub.Interval, sub.ConsentCurrencyCode ?? "USD", ct);
                }
                catch (ValidationException)
                {
                    declineReason = "plan_not_available";
                }
            }

            if (declineReason is null && price is not null && price.TotalAmount > (sub.ConsentAmount ?? 0m))
            {
                // The customer agreed to a price; a higher one needs a new agreement. Pause instead of charging more.
                sub.RevokeRenewal(now);
                _audit.Write(PaymentActorType.System, null, PaymentAuditActions.SubscriptionRenewalFailed, null, null, sub.Id,
                    new { reason = "price_above_consent", consent = sub.ConsentAmount, price = price.TotalAmount }, null);
                await _uow.SaveChangesAsync(ct);
                await _uow.CommitTransactionAsync(ct);
                await _billing.RenewalNeedsApprovalAsync(sub.UserId, sub.Id, tier, sub.CurrentPeriodEnd, ct);
                return true;
            }

            if (declineReason is null)
            {
                var plan = price!;
                order = PaymentOrder.Create(
                    sub.UserId, PaymentProductType.PlanSubscription, plan.ProductCode, plan.PlanId, null, plan.Description,
                    plan.Interval, 0, plan.CurrencyCode, plan.UnitAmount, plan.DiscountAmount, plan.TaxRatePercent, plan.TaxAmount,
                    plan.TotalAmount, plan.ExchangeRateToUsd, plan.PriceSource,
                    $"renewal:{sub.Id:N}:{sub.CurrentPeriodEnd:yyyyMMdd}:{sub.RenewalAttempts}", Guid.NewGuid().ToString("N"),
                    now.AddDays(1), now, isRenewal: true, subscriptionId: sub.Id);
                order.AttachProvider(provider!.Code, now);
                var (saved, created) = await _store.InsertOrderAsync(order, ct);
                if (!created)
                {
                    await _uow.CommitTransactionAsync(ct);
                    return true; // this attempt already exists; it will settle on its own
                }
                order = saved;
                _audit.Write(PaymentActorType.System, null, PaymentAuditActions.OrderCreated, order.Id, null, sub.Id,
                    new { renewal = true, attempt = sub.RenewalAttempts, order.TotalAmount, order.CurrencyCode }, order.CorrelationId);
            }
            else
            {
                await RecordFailureAsync(sub, tier, now, declineReason, ct);
            }

            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }

        if (order is null)
        {
            await _billing.SubscriptionRenewalFailedAsync(sub.UserId, sub.Id, sub.PendingPlanTier ?? sub.PlanTier, sub.GraceEndsAt ?? sub.CurrentPeriodEnd, ct);
            return false;
        }

        var charge = await provider!.ChargeStoredMethodAsync(new RecurringChargeRequest(
            order.Id, order.OrderNumber, order.Description, order.TotalAmount, order.CurrencyCode, sub.ConsentPaymentMethodRef!,
            order.IdempotencyKey, order.CorrelationId), ct);

        if (!charge.Succeeded || charge.Value is null)
        {
            if (charge.IsTransient)
            {
                // Provider unreachable: leave the order open; reconciliation will find out what really happened.
                _logger.LogWarning("Recurring charge could not be sent. OrderId={OrderId}, Code={Code}", order.Id, charge.ErrorCode);
                return false;
            }

            await _settlement.ApplyChargeOutcomeAsync(order.Id, new SettlementInput(PaymentEventKind.PaymentFailed, provider.Code, null, null,
                null, null, "recurring_failed", charge.ErrorCode ?? "declined", null, now, PaymentActorType.System, "renewal"), null, ct);
            await AfterRenewalFailureAsync(sub.Id, ct);
            return false;
        }

        var outcome = charge.Value;
        _store.AddTransaction(PaymentTransaction.Open(order.Id, PaymentTransactionKind.Charge, provider.Code, outcome.ProviderReference,
            order.TotalAmount, order.CurrencyCode, null, now));
        order.MarkPending(now);
        await _uow.SaveChangesAsync(ct);

        if (outcome.Kind == PaymentEventKind.PaymentSucceeded)
        {
            await _settlement.ApplyChargeOutcomeAsync(order.Id, new SettlementInput(PaymentEventKind.PaymentSucceeded, provider.Code,
                outcome.ProviderReference, null, order.TotalAmount, order.CurrencyCode, "recurring_succeeded", null, null, now,
                PaymentActorType.System, "renewal"), null, ct);
            return true;
        }

        if (outcome.Kind == PaymentEventKind.PaymentFailed)
        {
            await _settlement.ApplyChargeOutcomeAsync(order.Id, new SettlementInput(PaymentEventKind.PaymentFailed, provider.Code,
                outcome.ProviderReference, null, null, null, "recurring_failed", outcome.FailureCode ?? "declined", null, now,
                PaymentActorType.System, "renewal"), null, ct);
            await AfterRenewalFailureAsync(sub.Id, ct);
            return false;
        }

        return true; // pending: the provider's webhook (or reconciliation) settles it
    }

    private async Task AfterRenewalFailureAsync(Guid subscriptionId, CancellationToken ct)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        PaymentSubscription sub;
        await _uow.BeginTransactionAsync(ct);
        try
        {
            var found = await _store.GetSubscriptionAsync(subscriptionId, ct)!;
            await _uow.AcquireAdvisoryLockAsync(UserSubscriptionLock.ForUser(found!.UserId), ct);
            sub = (await _store.GetSubscriptionAsync(subscriptionId, ct))!;
            await RecordFailureAsync(sub, sub.PendingPlanTier ?? sub.PlanTier, now, "declined", ct);
            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }
        await _billing.SubscriptionRenewalFailedAsync(sub.UserId, sub.Id, sub.PendingPlanTier ?? sub.PlanTier, sub.GraceEndsAt ?? sub.CurrentPeriodEnd, ct);
    }

    /// <summary>Marks the failure, schedules the next try, and keeps the benefits alive until the grace window closes.</summary>
    private async Task RecordFailureAsync(PaymentSubscription sub, string tier, DateTime now, string reason, CancellationToken ct)
    {
        sub.RecordRenewalFailure(now);
        if (sub.GraceEndsAt is { } graceEnd)
        {
            var account = await _accounts.GetByIdAsync(sub.UserId, ct);
            if (account is { PlanId: { } planId } && planId == sub.PlanId && account.PlanExpiresAt is { } current && current < graceEnd && graceEnd > now)
                account.ActivatePlanByPayment(planId, graceEnd, now);
        }
        _audit.Write(PaymentActorType.System, null, PaymentAuditActions.SubscriptionRenewalFailed, null, null, sub.Id,
            new { reason, attempt = sub.RenewalAttempts, graceEnds = sub.GraceEndsAt, next = sub.NextRenewalAttemptAt, tier }, null);
    }

    // ── end of period ───────────────────────────────────────────────────────────────────────────
    public async Task<LifecycleSummary> FinalizeSubscriptionsAsync(int take, CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var ended = await _store.GetSubscriptionsPastPeriodEndAsync(now, take, ct);
        int ok = 0, bad = 0;

        foreach (var s in ended)
        {
            var id = s.Id;
            try
            {
                await _uow.BeginTransactionAsync(ct);
                try
                {
                    var found = (await _store.GetSubscriptionAsync(id, ct))!;
                    await _uow.AcquireAdvisoryLockAsync(UserSubscriptionLock.ForUser(found.UserId), ct);
                    var sub = (await _store.GetSubscriptionAsync(id, ct))!;

                    if (sub.Status == PaymentSubscriptionStatus.Active && sub.CurrentPeriodEnd <= now)
                    {
                        if (sub.AutoRenew && !sub.CancelAtPeriodEnd)
                        {
                            // Renewal did not complete in time: enter the grace window; retries continue.
                            await RecordFailureAsync(sub, sub.PlanTier, now, "period_ended_without_renewal", ct);
                        }
                        else
                        {
                            sub.MarkExpired(now);
                            _audit.Write(PaymentActorType.System, null, PaymentAuditActions.SubscriptionExpired, null, null, sub.Id, new { cancelled = sub.CancelAtPeriodEnd }, null);
                        }
                    }
                    else if (sub.Status == PaymentSubscriptionStatus.PastDue && sub.GraceEndsAt is { } graceEnd && graceEnd <= now)
                    {
                        sub.MarkExpired(now);
                        _audit.Write(PaymentActorType.System, null, PaymentAuditActions.SubscriptionExpired, null, null, sub.Id, new { reason = "grace_ended" }, null);
                    }

                    await _uow.SaveChangesAsync(ct);
                    await _uow.CommitTransactionAsync(ct);
                    ok++;
                }
                catch
                {
                    await _uow.RollbackTransactionAsync(ct);
                    throw;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                bad++;
                _store.ResetChangeTracking();
                _logger.LogError(ex, "Finalizing a subscription failed. SubscriptionId={SubscriptionId}", id);
            }
        }

        return new LifecycleSummary(ok, bad);
    }
}
