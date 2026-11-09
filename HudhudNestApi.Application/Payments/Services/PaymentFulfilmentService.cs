using MediatR;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Commands.ConfirmFeaturedListingPayment;
using HudhudNestApi.Application.Listings.Commands.ConfirmListingExtensionPayment;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Application.Plans.Interfaces;
using HudhudNestApi.Application.Plans.Services;
using HudhudNestApi.Application.Users;
using HudhudNestApi.Application.Users.Interfaces;
using HudhudNestApi.Domain.Payments.Entities;
using HudhudNestApi.Domain.Payments.Enums;
using HudhudNestApi.Domain.Transactions.Enums;

namespace HudhudNestApi.Application.Payments.Services;

public enum FulfilmentResult
{
    Granted,
    AlreadyDone,
    /// <summary>Paid, but undeliverable. A refund request was raised and the customer told.</summary>
    Undeliverable,
    NotPaid,
}

public interface IPaymentFulfilmentService
{
    /// <summary>Delivers what a PAID order bought. Idempotent: one entitlement per order, however many times it is called.</summary>
    Task<FulfilmentResult> FulfilAsync(Guid orderId, CancellationToken ct = default);

    /// <summary>Takes back what a fully refunded order delivered (plan period, featured placement).</summary>
    Task RevokeAsync(Guid orderId, CancellationToken ct = default);
}

/// <summary>
/// The only place a payment turns into a benefit. It reuses the platform's existing delivery code (plan activation on
/// UserAccount, the featured / extension confirm handlers) instead of copying it, so every rule about what can be
/// delivered stays in one place.
/// </summary>
public sealed class PaymentFulfilmentService : IPaymentFulfilmentService
{
    private readonly IPaymentStore _store;
    private readonly IUnitOfWork _uow;
    private readonly ISender _sender;
    private readonly IListingFeeRepository _fees;
    private readonly IPropertyRepository _properties;
    private readonly IUserAccountRepository _accounts;
    private readonly IPlanRepository _plans;
    private readonly IPlanRequestRepository _planRequests;
    private readonly IPaymentSubscriptionEngine _subscriptions;
    private readonly IPaymentRefundService _refunds;
    private readonly PaymentAuditWriter _audit;
    private readonly BillingNotifier _billing;
    private readonly TimeProvider _clock;
    private readonly ILogger<PaymentFulfilmentService> _logger;
    private readonly IAgencyListingVisibility? _agencyVisibility;

    public PaymentFulfilmentService(
        IPaymentStore store, IUnitOfWork uow, ISender sender, IListingFeeRepository fees, IPropertyRepository properties,
        IUserAccountRepository accounts, IPlanRepository plans, IPlanRequestRepository planRequests,
        IPaymentSubscriptionEngine subscriptions, IPaymentRefundService refunds, PaymentAuditWriter audit,
        BillingNotifier billing, TimeProvider clock, ILogger<PaymentFulfilmentService> logger,
        IAgencyListingVisibility? agencyVisibility = null)
    {
        _store = store; _uow = uow; _sender = sender; _fees = fees; _properties = properties; _accounts = accounts;
        _plans = plans; _planRequests = planRequests; _subscriptions = subscriptions; _refunds = refunds; _audit = audit;
        _billing = billing; _clock = clock; _logger = logger; _agencyVisibility = agencyVisibility;
    }

    public async Task<FulfilmentResult> FulfilAsync(Guid orderId, CancellationToken ct = default)
    {
        var order = await _store.GetOrderAsync(orderId, ct);
        if (order is null || !order.IsPaid) return FulfilmentResult.NotPaid;

        // Step 1 (own transaction): make sure the entitlement row exists. Its unique OrderId is the delivery guard.
        var (entitlement, attemptNumber) = await EnsureEntitlementAsync(order, ct);
        if (entitlement.Status is EntitlementStatus.Granted or EntitlementStatus.Revoked) return FulfilmentResult.AlreadyDone;
        if (entitlement.Status == EntitlementStatus.Failed) return FulfilmentResult.Undeliverable;

        try
        {
            return order.ProductType switch
            {
                PaymentProductType.PlanSubscription => await DeliverPlanAsync(order, ct),
                PaymentProductType.FeaturedListing or PaymentProductType.ListingExtension => await DeliverListingFeeAsync(order, attemptNumber, ct),
                _ => await FailAsync(order, "unsupported_product", ct),
            };
        }
        catch (Exception ex) when (ex is NotFoundException or ConflictException or ForbiddenException or ValidationException
                                       or Domain.Common.Exceptions.DomainException)
        {
            // A business rule says this cannot be delivered (listing sold meanwhile, plan withdrawn…): not worth retrying.
            return await FailAsync(order, ex.Message, ct);
        }
    }

    private async Task<(PaymentEntitlement Entitlement, int Attempt)> EnsureEntitlementAsync(PaymentOrder order, CancellationToken ct)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        await _uow.BeginTransactionAsync(ct);
        try
        {
            await _uow.AcquireAdvisoryLockAsync(PaymentLocks.ForOrder(order.Id), ct);
            var existing = await _store.GetEntitlementForOrderAsync(order.Id, ct);
            if (existing is not null)
            {
                await _uow.CommitTransactionAsync(ct);
                return (existing, 2);
            }

            var created = PaymentEntitlement.ForOrder(order, now);
            _store.AddEntitlement(created);
            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
            return (created, 1);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }
    }

    // ── plan ────────────────────────────────────────────────────────────────────────────────────
    private async Task<FulfilmentResult> DeliverPlanAsync(PaymentOrder order, CancellationToken ct)
    {
        var plan = order.PlanId is { } pid ? await _plans.GetByIdAsync(pid, ct) : null;
        if (plan is null) return await FailAsync(order, "The plan is no longer available.", ct);

        var now = _clock.GetUtcNow().UtcDateTime;
        DateTime periodEnd;

        await _uow.BeginTransactionAsync(ct);
        try
        {
            await _uow.AcquireAdvisoryLockAsync(UserSubscriptionLock.ForUser(order.UserId), ct);
            await _uow.AcquireAdvisoryLockAsync(PaymentLocks.ForOrder(order.Id), ct);

            var entitlement = (await _store.GetEntitlementForOrderAsync(order.Id, ct))!;
            if (entitlement.Status == EntitlementStatus.Granted)
            {
                await _uow.CommitTransactionAsync(ct);
                return FulfilmentResult.AlreadyDone;
            }

            var account = await _accounts.GetByIdAsync(order.UserId, ct)
                ?? throw new NotFoundException("The account no longer exists.");

            var charge = await _store.GetChargeForOrderAsync(order.Id, ct);
            var sub = await _subscriptions.ApplyPaidPlanAsync(order, plan, charge?.PaymentMethodRef, ct);
            periodEnd = sub.CurrentPeriodEnd;

            // Never shorten an expiry that is already further out (e.g. an administrator's grant).
            var expires = account.PlanExpiresAt is { } current && account.PlanId == plan.Id && current > periodEnd ? current : periodEnd;
            account.ActivatePlanByPayment(plan.Id, expires, now);

            // A payment settles whatever the customer had asked for by hand.
            (await _planRequests.GetPendingForUserAsync(order.UserId, ct))?.Supersede(now);

            entitlement.Grant(now, expires, now);
            _audit.Write(PaymentActorType.System, null, PaymentAuditActions.EntitlementGranted, order.Id, null, sub.Id,
                new { plan = plan.Tier, until = expires }, order.CorrelationId);

            var outbox = await _store.GetOutboxForOrderAsync(order.Id, ct);
            outbox?.MarkProcessed(now);

            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }

        if (_agencyVisibility is not null)
        {
            try { await _agencyVisibility.RestoreForRenewedOwnerAsync(order.UserId, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { _logger.LogWarning(ex, "Restoring office listings after a paid plan failed. UserId={UserId}", order.UserId); }
        }

        if (order.IsRenewal)
            await _billing.SubscriptionRenewedAsync(order.UserId, order.Id, plan.Tier, periodEnd, ct);
        else
            await _billing.PaymentSucceededAsync(order.UserId, order.Id, order.OrderNumber, order.TotalAmount, order.CurrencyCode, ct);

        return FulfilmentResult.Granted;
    }

    // ── listing fees ────────────────────────────────────────────────────────────────────────────
    private async Task<FulfilmentResult> DeliverListingFeeAsync(PaymentOrder order, int attemptNumber, CancellationToken ct)
    {
        if (order.FeeTransactionId is not { } feeId) return await FailAsync(order, "The listing fee record is missing.", ct);

        var featured = order.ProductType == PaymentProductType.FeaturedListing;
        var fee = await _fees.GetByIdAsync(feeId, ct);
        if (fee is null) return await FailAsync(order, "The listing fee record no longer exists.", ct);

        DateTime? until = null;
        if (fee.Status == TransactionStatus.Pending)
        {
            // Existing, audited delivery code: it re-checks that the listing can still receive this and applies it atomically.
            until = featured
                ? await _sender.Send(new ConfirmFeaturedListingPaymentCommand(feeId, Guid.Empty), ct)
                : await _sender.Send(new ConfirmListingExtensionPaymentCommand(feeId, Guid.Empty), ct);
        }
        else if (fee.Status == TransactionStatus.Completed && attemptNumber > 1)
        {
            // A previous attempt of ours confirmed it and then crashed before recording the grant.
            var property = await _properties.GetByIdAsync(order.PropertyId ?? Guid.Empty, ct);
            until = featured ? property?.FeaturedUntil : property?.ExpiresAt;
        }
        else
        {
            return await FailAsync(order, "This listing fee was already settled another way.", ct);
        }

        var now = _clock.GetUtcNow().UtcDateTime;
        await _uow.BeginTransactionAsync(ct);
        try
        {
            await _uow.AcquireAdvisoryLockAsync(PaymentLocks.ForOrder(order.Id), ct);
            var entitlement = (await _store.GetEntitlementForOrderAsync(order.Id, ct))!;
            if (entitlement.Status != EntitlementStatus.Granted)
            {
                entitlement.Grant(now, until, now);
                _audit.Write(PaymentActorType.System, null, PaymentAuditActions.EntitlementGranted, order.Id, null, null,
                    new { product = order.ProductType.ToString(), propertyId = order.PropertyId, until }, order.CorrelationId);
            }

            var outbox = await _store.GetOutboxForOrderAsync(order.Id, ct);
            outbox?.MarkProcessed(now);

            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }

        await _billing.PaymentSucceededAsync(order.UserId, order.Id, order.OrderNumber, order.TotalAmount, order.CurrencyCode, ct);
        return FulfilmentResult.Granted;
    }

    private async Task<FulfilmentResult> FailAsync(PaymentOrder order, string reason, CancellationToken ct)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        await _uow.BeginTransactionAsync(ct);
        try
        {
            await _uow.AcquireAdvisoryLockAsync(PaymentLocks.ForOrder(order.Id), ct);
            var entitlement = (await _store.GetEntitlementForOrderAsync(order.Id, ct))!;
            if (entitlement.Status == EntitlementStatus.Failed)
            {
                await _uow.CommitTransactionAsync(ct);
                return FulfilmentResult.Undeliverable;
            }

            entitlement.Fail(reason, now);
            _audit.Write(PaymentActorType.System, null, PaymentAuditActions.EntitlementFailed, order.Id, null, null,
                new { reason }, order.CorrelationId);

            var outbox = await _store.GetOutboxForOrderAsync(order.Id, ct);
            outbox?.MarkProcessed(now);

            // Paid but not delivered: ask for the whole amount back so the customer is never left paying for nothing.
            await _refunds.RaiseSystemRefundAsync(order, $"Not delivered: {reason}", ct);

            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }

        _logger.LogWarning("Paid order could not be delivered, refund requested. OrderId={OrderId}, Reason={Reason}", order.Id, reason);
        await _billing.PaymentDeliveryFailedAsync(order.UserId, order.Id, order.OrderNumber, reason.Length > 160 ? reason[..160] : reason, ct);
        return FulfilmentResult.Undeliverable;
    }

    public async Task RevokeAsync(Guid orderId, CancellationToken ct = default)
    {
        var order = await _store.GetOrderAsync(orderId, ct);
        if (order is null) return;
        var entitlement = await _store.GetEntitlementForOrderAsync(orderId, ct);
        if (entitlement is not { Status: EntitlementStatus.Granted }) return;

        var now = _clock.GetUtcNow().UtcDateTime;
        if (order.ProductType == PaymentProductType.PlanSubscription)
        {
            var account = await _accounts.GetByIdAsync(order.UserId, ct);
            account?.EndPaidPlanNow(now);
            var sub = await _store.GetLiveSubscriptionForUserAsync(order.UserId, ct);
            if (sub is not null && sub.LatestOrderId == order.Id) sub.MarkExpired(now);
        }
        else if (order.ProductType == PaymentProductType.FeaturedListing && order.PropertyId is { } pid)
        {
            var property = await _properties.GetByIdAsync(pid, ct);
            if (property is not null)
            {
                property.ClearFeatured();
                _properties.Update(property);
            }
        }

        entitlement.Revoke(now);
    }
}
