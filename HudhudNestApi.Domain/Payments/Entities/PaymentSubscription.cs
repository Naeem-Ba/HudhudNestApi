using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Domain.Payments.Entities;

/// <summary>
/// The billing contract behind a paid plan. It is deliberately separate from the payment: a subscription can be
/// Active while a renewal payment is still pending (grace period). The benefits themselves are still read from
/// UserAccount.PlanId / PlanExpiresAt (the existing source of truth for quotas); this row decides when that expiry
/// moves, and records the customer's consent to renewals.
///
/// Automatic renewal happens only with a documented authorization (<see cref="RenewalAuthorization"/>): who agreed,
/// when, to which terms and to which amount. A renewal never charges more than that amount.
/// </summary>
public sealed class PaymentSubscription : BaseEntity
{
    public const int GraceDays = 7;
    public static readonly int[] RetryOffsetsDays = [0, 1, 3, 5];

    private PaymentSubscription() { }

    public Guid UserId { get; private set; }
    public Guid PlanId { get; private set; }
    public string PlanTier { get; private set; } = string.Empty;
    public BillingInterval Interval { get; private set; }
    public PaymentSubscriptionStatus Status { get; private set; } = PaymentSubscriptionStatus.Active;

    public DateTime CurrentPeriodStart { get; private set; }
    public DateTime CurrentPeriodEnd { get; private set; }

    public bool CancelAtPeriodEnd { get; private set; }
    public DateTime? CancelledAt { get; private set; }

    /// <summary>A downgrade the customer asked for; it takes effect when the current period ends.</summary>
    public Guid? PendingPlanId { get; private set; }
    public string? PendingPlanTier { get; private set; }

    // ── renewal consent ──────────────────────────────────────────────────────────────────────────────
    public bool AutoRenew { get; private set; }
    public RenewalAuthorizationStatus RenewalAuthorization { get; private set; } = RenewalAuthorizationStatus.None;
    public DateTime? ConsentAcceptedAt { get; private set; }
    public string? ConsentTermsVersion { get; private set; }
    public decimal? ConsentAmount { get; private set; }
    public string? ConsentCurrencyCode { get; private set; }
    public string? ConsentProviderCode { get; private set; }

    /// <summary>The provider's opaque token for the stored payment method (never card data).</summary>
    public string? ConsentPaymentMethodRef { get; private set; }

    // ── renewal retry state ──────────────────────────────────────────────────────────────────────────
    public int RenewalAttempts { get; private set; }
    public DateTime? NextRenewalAttemptAt { get; private set; }
    public DateTime? GraceEndsAt { get; private set; }
    public Guid? LatestOrderId { get; private set; }

    public static PaymentSubscription Start(
        Guid userId, Guid planId, string planTier, BillingInterval interval, DateTime periodStart, Guid orderId, DateTime utcNow)
    {
        if (interval == BillingInterval.OneTime) throw new DomainException("A subscription needs a monthly or yearly interval.");
        return new PaymentSubscription
        {
            UserId = userId,
            PlanId = planId,
            PlanTier = planTier,
            Interval = interval,
            CurrentPeriodStart = periodStart,
            CurrentPeriodEnd = AddPeriod(periodStart, interval),
            LatestOrderId = orderId,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };
    }

    public static DateTime AddPeriod(DateTime from, BillingInterval interval) => interval switch
    {
        BillingInterval.Monthly => from.AddMonths(1),
        BillingInterval.Yearly => from.AddYears(1),
        _ => throw new DomainException("Unsupported billing interval."),
    };

    public bool IsLive => Status is PaymentSubscriptionStatus.Active or PaymentSubscriptionStatus.PastDue;

    /// <summary>A paid renewal (or an early renewal): the period moves on from its current end if still running.</summary>
    public void Renew(Guid orderId, DateTime utcNow)
    {
        var from = CurrentPeriodEnd > utcNow && Status == PaymentSubscriptionStatus.Active ? CurrentPeriodEnd : utcNow;
        CurrentPeriodStart = from;
        CurrentPeriodEnd = AddPeriod(from, Interval);
        Status = PaymentSubscriptionStatus.Active;
        RenewalAttempts = 0;
        NextRenewalAttemptAt = null;
        GraceEndsAt = null;
        CancelAtPeriodEnd = false;
        CancelledAt = null;
        LatestOrderId = orderId;
        UpdatedAt = utcNow;
    }

    /// <summary>An upgrade (or plan change) that was paid: starts a fresh period on the new plan.</summary>
    public void SwitchPlan(Guid planId, string planTier, BillingInterval interval, Guid orderId, DateTime utcNow)
    {
        PlanId = planId;
        PlanTier = planTier;
        Interval = interval;
        CurrentPeriodStart = utcNow;
        CurrentPeriodEnd = AddPeriod(utcNow, interval);
        Status = PaymentSubscriptionStatus.Active;
        PendingPlanId = null;
        PendingPlanTier = null;
        RenewalAttempts = 0;
        NextRenewalAttemptAt = null;
        GraceEndsAt = null;
        CancelAtPeriodEnd = false;
        CancelledAt = null;
        LatestOrderId = orderId;
        UpdatedAt = utcNow;
    }

    public void AuthorizeRenewal(
        DateTime acceptedAt, string termsVersion, decimal amount, string currencyCode, string providerCode,
        string? paymentMethodRef, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(termsVersion)) throw new DomainException("Terms version is required.");
        if (amount <= 0) throw new DomainException("Authorized amount must be greater than zero.");
        AutoRenew = true;
        RenewalAuthorization = RenewalAuthorizationStatus.Authorized;
        ConsentAcceptedAt = acceptedAt;
        ConsentTermsVersion = termsVersion;
        ConsentAmount = amount;
        ConsentCurrencyCode = currencyCode.ToUpperInvariant();
        ConsentProviderCode = providerCode;
        ConsentPaymentMethodRef = paymentMethodRef;
        UpdatedAt = utcNow;
    }

    public void RevokeRenewal(DateTime utcNow)
    {
        AutoRenew = false;
        if (RenewalAuthorization == RenewalAuthorizationStatus.Authorized)
            RenewalAuthorization = RenewalAuthorizationStatus.Revoked;
        NextRenewalAttemptAt = null;
        UpdatedAt = utcNow;
    }

    /// <summary>Stop at the end of the paid period; the benefits already paid for continue until then.</summary>
    public void RequestCancellation(DateTime utcNow)
    {
        if (!IsLive) throw new DomainException("The subscription is not active.");
        CancelAtPeriodEnd = true;
        CancelledAt = utcNow;
        RevokeRenewal(utcNow);
    }

    public void ResumeBeforeEnd(DateTime utcNow)
    {
        if (Status != PaymentSubscriptionStatus.Active || !CancelAtPeriodEnd)
            throw new DomainException("There is no pending cancellation to undo.");
        if (CurrentPeriodEnd <= utcNow) throw new DomainException("The period already ended.");
        CancelAtPeriodEnd = false;
        CancelledAt = null;
        UpdatedAt = utcNow;
    }

    public void SchedulePlanChange(Guid planId, string planTier, DateTime utcNow)
    {
        if (!IsLive) throw new DomainException("The subscription is not active.");
        PendingPlanId = planId;
        PendingPlanTier = planTier;
        UpdatedAt = utcNow;
    }

    public void ClearScheduledChange(DateTime utcNow)
    {
        PendingPlanId = null;
        PendingPlanTier = null;
        UpdatedAt = utcNow;
    }

    /// <summary>Applies a scheduled downgrade at the period boundary (no charge until the next renewal order).</summary>
    public void ApplyScheduledChange(Guid planId, string planTier, DateTime utcNow)
    {
        PlanId = planId;
        PlanTier = planTier;
        PendingPlanId = null;
        PendingPlanTier = null;
        UpdatedAt = utcNow;
    }

    /// <summary>A renewal charge failed: stay live (PastDue) until the grace window closes, retrying on a schedule.</summary>
    public void RecordRenewalFailure(DateTime utcNow)
    {
        RenewalAttempts++;
        GraceEndsAt ??= CurrentPeriodEnd.AddDays(GraceDays);
        Status = PaymentSubscriptionStatus.PastDue;
        NextRenewalAttemptAt = RenewalAttempts < RetryOffsetsDays.Length
            ? CurrentPeriodEnd.AddDays(RetryOffsetsDays[RenewalAttempts])
            : null;
        if (NextRenewalAttemptAt is { } next && next < utcNow) NextRenewalAttemptAt = utcNow.AddHours(12);
        UpdatedAt = utcNow;
    }

    public void ScheduleFirstRenewal(DateTime utcNow)
    {
        NextRenewalAttemptAt = CurrentPeriodEnd.AddDays(-1) < utcNow ? utcNow : CurrentPeriodEnd.AddDays(-1);
        UpdatedAt = utcNow;
    }

    public void MarkExpired(DateTime utcNow)
    {
        Status = CancelAtPeriodEnd ? PaymentSubscriptionStatus.Cancelled : PaymentSubscriptionStatus.Expired;
        NextRenewalAttemptAt = null;
        AutoRenew = false;
        UpdatedAt = utcNow;
    }
}
