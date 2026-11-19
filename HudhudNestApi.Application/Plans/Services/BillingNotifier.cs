using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Notifications.Interfaces;
using HudhudNestApi.Application.Notifications.Localization;
using HudhudNestApi.Domain.Notifications.Enums;

namespace HudhudNestApi.Application.Plans.Services;

/// <summary>
/// QA Phase 13 (P13-D03): there is no payment gateway, so the user pays by hand and used to hear nothing back. This tells
/// them what became of a plan request or listing fee and when their plan ends. Called after the decision is committed and
/// never throws: a notice that fails is logged and the decision stays.
/// </summary>
public sealed class BillingNotifier
{
    private readonly INotificationService _notifications;
    private readonly ILogger<BillingNotifier> _logger;

    public BillingNotifier(INotificationService notifications, ILogger<BillingNotifier> logger)
    {
        _notifications = notifications;
        _logger = logger;
    }

    public Task PlanRequestApprovedAsync(Guid userId, Guid requestId, string tier, DateTime? expiresAt, CancellationToken ct)
        => SendAsync(userId, NotificationType.PlanRequestApproved, requestId, $"plan-approved:{requestId:N}",
            NotificationText.Of(NotificationKeys.PlanRequestApproved,
                ("plan", NotificationKeys.PlanName(tier)),
                ("until", expiresAt)),
            ct);

    public Task PlanRequestRejectedAsync(Guid userId, Guid requestId, string tier, string? reason, CancellationToken ct)
    {
        var plan = NotificationKeys.PlanName(tier);
        var text = string.IsNullOrWhiteSpace(reason)
            ? NotificationText.Of(NotificationKeys.PlanRequestRejected, ("plan", plan))
            : NotificationText.Of(NotificationKeys.PlanRequestRejectedWithReason,
                ("plan", plan), ("reason", NotificationText.FromLiteral(reason.Trim())));
        return SendAsync(userId, NotificationType.PlanRequestRejected, requestId, $"plan-rejected:{requestId:N}", text, ct);
    }

    public Task ListingExtensionConfirmedAsync(Guid userId, Guid transactionId, string title, DateTime expiresAt, CancellationToken ct)
        => SendAsync(userId, NotificationType.ListingFeeConfirmed, transactionId, $"fee-confirmed:{transactionId:N}",
            NotificationText.Of(NotificationKeys.ListingFeeConfirmedExtension,
                ("title", NotificationText.FromLiteral(title)), ("until", expiresAt)),
            ct);

    public Task ListingFeaturedConfirmedAsync(Guid userId, Guid transactionId, string title, DateTime featuredUntil, CancellationToken ct)
        => SendAsync(userId, NotificationType.ListingFeeConfirmed, transactionId, $"fee-confirmed:{transactionId:N}",
            NotificationText.Of(NotificationKeys.ListingFeeConfirmedFeatured,
                ("title", NotificationText.FromLiteral(title)), ("until", featuredUntil)),
            ct);

    public Task ListingFeeRejectedAsync(Guid userId, Guid transactionId, bool isFeatured, string title, string? reason, CancellationToken ct)
    {
        var kind = NotificationText.Of(isFeatured ? NotificationKeys.FeeKindFeatured : NotificationKeys.FeeKindExtension);
        var titleText = NotificationText.FromLiteral(title);
        var text = string.IsNullOrWhiteSpace(reason)
            ? NotificationText.Of(NotificationKeys.ListingFeeRejected, ("kind", kind), ("title", titleText))
            : NotificationText.Of(NotificationKeys.ListingFeeRejectedWithReason,
                ("kind", kind), ("title", titleText), ("reason", NotificationText.FromLiteral(reason.Trim())));
        return SendAsync(userId, NotificationType.ListingFeeRejected, transactionId, $"fee-rejected:{transactionId:N}", text, ct);
    }

    public Task ExtraListingApprovedAsync(Guid userId, Guid requestId, CancellationToken ct)
        => SendAsync(userId, NotificationType.ListingFeeConfirmed, requestId, $"extra-listing-approved:{requestId:N}",
            NotificationText.Of(NotificationKeys.ExtraListingApproved), ct);

    public Task ExtraListingRejectedAsync(Guid userId, Guid requestId, string? reason, CancellationToken ct)
    {
        var text = string.IsNullOrWhiteSpace(reason)
            ? NotificationText.Of(NotificationKeys.ExtraListingRejected)
            : NotificationText.Of(NotificationKeys.ExtraListingRejectedWithReason,
                ("reason", NotificationText.FromLiteral(reason.Trim())));
        return SendAsync(userId, NotificationType.ListingFeeRejected, requestId, $"extra-listing-rejected:{requestId:N}", text, ct);
    }

    /// <summary>One notice per plan end date, so a renewal that moves the date earns a fresh warning.</summary>
    public Task PlanExpiringSoonAsync(Guid userId, string tier, DateTime expiresAt, CancellationToken ct)
        => SendAsync(userId, NotificationType.PlanExpiringSoon, null, $"plan-expiring:{userId:N}:{expiresAt:yyyyMMddHHmm}",
            NotificationText.Of(NotificationKeys.PlanExpiringSoon,
                ("plan", NotificationKeys.PlanName(tier)), ("until", expiresAt)),
            ct);

    public Task PlanExpiredAsync(Guid userId, string tier, DateTime expiredAt, CancellationToken ct)
        => SendAsync(userId, NotificationType.PlanExpired, null, $"plan-expired:{userId:N}:{expiredAt:yyyyMMddHHmm}",
            NotificationText.Of(NotificationKeys.PlanExpired, ("plan", NotificationKeys.PlanName(tier))),
            ct);

    // ── online payments ─────────────────────────────────────────────────────────────────────────
    public Task PaymentSucceededAsync(Guid userId, Guid orderId, string orderNumber, decimal amount, string currency, CancellationToken ct)
        => SendAsync(userId, NotificationType.PaymentSucceeded, orderId, $"pay-ok:{orderId:N}",
            NotificationText.Of(NotificationKeys.PaymentSucceeded, ("amount", amount), ("currency", currency), ("order", orderNumber)), ct);

    public Task PaymentFailedAsync(Guid userId, Guid orderId, string orderNumber, CancellationToken ct)
        => SendAsync(userId, NotificationType.PaymentFailed, orderId, $"pay-failed:{orderId:N}",
            NotificationText.Of(NotificationKeys.PaymentFailed, ("order", orderNumber)), ct);

    public Task PaymentPendingAsync(Guid userId, Guid orderId, string orderNumber, CancellationToken ct)
        => SendAsync(userId, NotificationType.PaymentPending, orderId, $"pay-pending:{orderId:N}",
            NotificationText.Of(NotificationKeys.PaymentPending, ("order", orderNumber)), ct);

    public Task PaymentRefundedAsync(Guid userId, Guid orderId, Guid refundId, string orderNumber, decimal amount, string currency, CancellationToken ct)
        => SendAsync(userId, NotificationType.PaymentRefunded, orderId, $"pay-refund:{refundId:N}",
            NotificationText.Of(NotificationKeys.PaymentRefunded, ("amount", amount), ("currency", currency), ("order", orderNumber)), ct);

    public Task SubscriptionRenewedAsync(Guid userId, Guid orderId, string tier, DateTime until, CancellationToken ct)
        => SendAsync(userId, NotificationType.SubscriptionRenewed, orderId, $"sub-renewed:{orderId:N}",
            NotificationText.Of(NotificationKeys.SubscriptionRenewed, ("plan", NotificationKeys.PlanName(tier)), ("until", until)), ct);

    public Task SubscriptionRenewalFailedAsync(Guid userId, Guid orderId, string tier, DateTime graceUntil, CancellationToken ct)
        => SendAsync(userId, NotificationType.SubscriptionRenewalFailed, orderId, $"sub-renewal-failed:{orderId:N}",
            NotificationText.Of(NotificationKeys.SubscriptionRenewalFailed, ("plan", NotificationKeys.PlanName(tier)), ("until", graceUntil)), ct);

    public Task SubscriptionCancelledAsync(Guid userId, Guid subscriptionId, string tier, DateTime until, CancellationToken ct)
        => SendAsync(userId, NotificationType.SubscriptionCancelled, subscriptionId, $"sub-cancelled:{subscriptionId:N}:{until:yyyyMMdd}",
            NotificationText.Of(NotificationKeys.SubscriptionCancelled, ("plan", NotificationKeys.PlanName(tier)), ("until", until)), ct);

    public Task PaymentDeliveryFailedAsync(Guid userId, Guid orderId, string orderNumber, string reason, CancellationToken ct)
        => SendAsync(userId, NotificationType.PaymentDeliveryFailed, orderId, $"pay-delivery-failed:{orderId:N}",
            NotificationText.Of(NotificationKeys.PaymentDeliveryFailed, ("order", orderNumber), ("reason", NotificationText.FromLiteral(reason))), ct);

    public Task RenewalNeedsApprovalAsync(Guid userId, Guid subscriptionId, string tier, DateTime periodEnd, CancellationToken ct)
        => SendAsync(userId, NotificationType.SubscriptionRenewalNeedsApproval, subscriptionId, $"sub-needs-approval:{subscriptionId:N}:{periodEnd:yyyyMMdd}",
            NotificationText.Of(NotificationKeys.SubscriptionRenewalNeedsApproval, ("plan", NotificationKeys.PlanName(tier))), ct);

    private async Task SendAsync(
        Guid userId, NotificationType type, Guid? relatedEntityId, string dedupeKey, NotificationText text, CancellationToken ct)
    {
        try
        {
            await _notifications.NotifyBillingAsync(userId, type, text, relatedEntityId, dedupeKey, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex,
                "Billing notification failed. UserId={UserId}, Type={Type}, RelatedEntityId={RelatedEntityId}",
                userId, type, relatedEntityId);
        }
    }
}
