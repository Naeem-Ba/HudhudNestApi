using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Payments.Dtos;
using HudhudNestApi.Application.Payments.Providers;
using HudhudNestApi.Application.Plans.Interfaces;
using HudhudNestApi.Application.Plans.Services;
using HudhudNestApi.Application.Users;
using HudhudNestApi.Domain.Payments.Entities;
using HudhudNestApi.Domain.Payments.Enums;
using HudhudNestApi.Domain.Plans.Constants;
using HudhudNestApi.Domain.Plans.Entities;

namespace HudhudNestApi.Application.Payments.Services;

/// <summary>Internal: applies a paid plan order to the user's subscription. Called by delivery, already inside a transaction.</summary>
public interface IPaymentSubscriptionEngine
{
    Task<PaymentSubscription> ApplyPaidPlanAsync(PaymentOrder order, Plan plan, string? paymentMethodRef, CancellationToken ct = default);
}

/// <summary>What the customer can do with their subscription.</summary>
public interface IPaymentSubscriptionService
{
    Task<PaymentSubscriptionDto?> GetMineAsync(Guid userId, CancellationToken ct = default);
    Task<PaymentSubscriptionDto> CancelAsync(Guid userId, CancellationToken ct = default);
    Task<PaymentSubscriptionDto> ResumeAsync(Guid userId, CancellationToken ct = default);
    Task<SubscriptionChangeResultDto> ChangePlanAsync(Guid userId, string planTier, CancellationToken ct = default);
}

public sealed class PaymentSubscriptionService : IPaymentSubscriptionEngine, IPaymentSubscriptionService
{
    private readonly IPaymentStore _store;
    private readonly IPlanRepository _plans;
    private readonly IUnitOfWork _uow;
    private readonly IPaymentProviderRegistry _registry;
    private readonly PaymentAuditWriter _audit;
    private readonly BillingNotifier _billing;
    private readonly TimeProvider _clock;
    private readonly ILogger<PaymentSubscriptionService> _logger;

    public PaymentSubscriptionService(
        IPaymentStore store, IPlanRepository plans, IUnitOfWork uow, IPaymentProviderRegistry registry,
        PaymentAuditWriter audit, BillingNotifier billing, TimeProvider clock, ILogger<PaymentSubscriptionService> logger)
    {
        _store = store; _plans = plans; _uow = uow; _registry = registry; _audit = audit; _billing = billing; _clock = clock; _logger = logger;
    }

    public async Task<PaymentSubscription> ApplyPaidPlanAsync(PaymentOrder order, Plan plan, string? paymentMethodRef, CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var interval = order.BillingInterval;
        var sub = await _store.GetLiveSubscriptionForUserAsync(order.UserId, ct);
        string action;

        if (sub is null)
        {
            sub = PaymentSubscription.Start(order.UserId, plan.Id, plan.Tier, interval, now, order.Id, now);
            _store.AddSubscription(sub);
            action = PaymentAuditActions.SubscriptionStarted;
        }
        else if (sub.PlanId == plan.Id && sub.Interval == interval)
        {
            sub.Renew(order.Id, now);
            action = PaymentAuditActions.SubscriptionRenewed;
        }
        else
        {
            // Different plan or interval (an upgrade, or a switch between monthly and yearly): a fresh period on the new terms.
            sub.SwitchPlan(plan.Id, plan.Tier, interval, order.Id, now);
            action = PaymentAuditActions.SubscriptionPlanChangeApplied;
        }

        if (order.AutoRenewRequested && order.ConsentAcceptedAt is { } accepted && order.ConsentTermsVersion is { } terms)
        {
            sub.AuthorizeRenewal(accepted, terms, order.TotalAmount, order.CurrencyCode, order.ProviderCode ?? string.Empty, paymentMethodRef, now);
            sub.ScheduleFirstRenewal(now);
            _audit.Write(PaymentActorType.Customer, order.UserId, PaymentAuditActions.SubscriptionConsentRecorded, order.Id, null, sub.Id,
                new { accepted, terms, amount = order.TotalAmount, currency = order.CurrencyCode, provider = order.ProviderCode }, order.CorrelationId);
        }
        else if (sub.AutoRenew && order.IsRenewal)
        {
            sub.ScheduleFirstRenewal(now);
        }

        _audit.Write(PaymentActorType.System, null, action, order.Id, null, sub.Id,
            new { plan = plan.Tier, interval = interval.ToString(), periodEnd = sub.CurrentPeriodEnd }, order.CorrelationId);
        return sub;
    }

    public async Task<PaymentSubscriptionDto?> GetMineAsync(Guid userId, CancellationToken ct = default)
    {
        var sub = await _store.GetLiveSubscriptionForUserAsync(userId, ct);
        return sub is null ? null : Map(sub);
    }

    public async Task<PaymentSubscriptionDto> CancelAsync(Guid userId, CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        PaymentSubscription sub;
        await _uow.BeginTransactionAsync(ct);
        try
        {
            await _uow.AcquireAdvisoryLockAsync(UserSubscriptionLock.ForUser(userId), ct);
            sub = await _store.GetLiveSubscriptionForUserAsync(userId, ct)
                ?? throw new NotFoundException("You have no active subscription.");
            if (sub.CancelAtPeriodEnd)
            {
                await _uow.CommitTransactionAsync(ct);
                return Map(sub);
            }

            sub.RequestCancellation(now);
            _audit.Write(PaymentActorType.Customer, userId, PaymentAuditActions.SubscriptionCancelRequested, null, null, sub.Id,
                new { periodEnd = sub.CurrentPeriodEnd }, null);
            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }

        // Stop provider-side billing too (best effort: our own engine will not charge a cancelled subscription anyway).
        if (!string.IsNullOrEmpty(sub.ConsentProviderCode) && !string.IsNullOrEmpty(sub.ConsentPaymentMethodRef)
            && _registry.Find(sub.ConsentProviderCode) is { } provider)
        {
            var result = await provider.CancelSubscriptionAsync(sub.ConsentPaymentMethodRef, ct);
            if (!result.Succeeded && result.ErrorCode != "not_supported")
                _logger.LogWarning("Provider-side subscription cancel failed. Provider={Provider}, SubscriptionId={Id}, Code={Code}", provider.Code, sub.Id, result.ErrorCode);
        }

        await _billing.SubscriptionCancelledAsync(userId, sub.Id, sub.PlanTier, sub.CurrentPeriodEnd, ct);
        return Map(sub);
    }

    public async Task<PaymentSubscriptionDto> ResumeAsync(Guid userId, CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        await _uow.BeginTransactionAsync(ct);
        try
        {
            await _uow.AcquireAdvisoryLockAsync(UserSubscriptionLock.ForUser(userId), ct);
            var sub = await _store.GetLiveSubscriptionForUserAsync(userId, ct)
                ?? throw new NotFoundException("You have no active subscription.");
            try { sub.ResumeBeforeEnd(now); }
            catch (Domain.Common.Exceptions.DomainException ex) { throw new ConflictException(ex.Message, "SUBSCRIPTION_NOTHING_TO_RESUME"); }

            _audit.Write(PaymentActorType.Customer, userId, PaymentAuditActions.SubscriptionResumed, null, null, sub.Id, null, null);
            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
            return Map(sub);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }
    }

    public async Task<SubscriptionChangeResultDto> ChangePlanAsync(Guid userId, string planTier, CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var target = await _plans.GetByTierAsync(planTier.Trim().ToLowerInvariant(), ct)
            ?? throw new ValidationException("PlanTier", $"'{planTier}' is not a known, active plan.", "PLAN_TIER_UNKNOWN");

        await _uow.BeginTransactionAsync(ct);
        try
        {
            await _uow.AcquireAdvisoryLockAsync(UserSubscriptionLock.ForUser(userId), ct);
            var sub = await _store.GetLiveSubscriptionForUserAsync(userId, ct)
                ?? throw new NotFoundException("You have no active subscription.");

            if (target.Id == sub.PlanId)
            {
                if (sub.PendingPlanId is not null) sub.ClearScheduledChange(now);
                await _uow.SaveChangesAsync(ct);
                await _uow.CommitTransactionAsync(ct);
                return new SubscriptionChangeResultDto("unchanged", Map(sub));
            }

            if (string.Equals(target.Tier, PlanTiers.Free, StringComparison.OrdinalIgnoreCase))
                throw new ConflictException("To stop paying, cancel the subscription instead; the free plan applies when it ends.", "PAYMENT_USE_CANCEL");

            if (!string.Equals(target.PriceKind, "monthly", StringComparison.Ordinal) || target.PriceUsd is not > 0m)
                throw new ValidationException("PlanTier", "This plan is not sold online. Contact us.", "PLAN_NOT_PURCHASABLE");

            var current = await _plans.GetByIdAsync(sub.PlanId, ct);
            var currentPrice = current?.PriceUsd ?? decimal.MaxValue;
            if (target.PriceUsd!.Value > currentPrice)
            {
                await _uow.CommitTransactionAsync(ct);
                return new SubscriptionChangeResultDto("checkout_required", Map(sub));
            }

            // Downgrade: nothing is charged or taken away now; it applies when the paid period ends.
            sub.SchedulePlanChange(target.Id, target.Tier, now);
            _audit.Write(PaymentActorType.Customer, userId, PaymentAuditActions.SubscriptionPlanChangeScheduled, null, null, sub.Id,
                new { from = sub.PlanTier, to = target.Tier, at = sub.CurrentPeriodEnd }, null);
            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
            return new SubscriptionChangeResultDto("scheduled", Map(sub));
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }
    }

    internal static PaymentSubscriptionDto Map(PaymentSubscription s)
        => new(s.Id, s.PlanTier, s.Interval.ToString(), s.Status.ToString(), s.CurrentPeriodStart, s.CurrentPeriodEnd,
            s.CancelAtPeriodEnd, s.AutoRenew, s.RenewalAuthorization.ToString(), s.ConsentAcceptedAt, s.ConsentAmount,
            s.ConsentCurrencyCode, s.PendingPlanTier, s.GraceEndsAt, s.NextRenewalAttemptAt, s.RenewalAttempts);
}
