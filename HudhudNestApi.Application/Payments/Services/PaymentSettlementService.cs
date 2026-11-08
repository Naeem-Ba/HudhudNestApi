using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Plans.Services;
using HudhudNestApi.Application.Payments.Providers;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Payments.Entities;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Application.Payments.Services;

public sealed record SettlementInput(
    PaymentEventKind Kind,
    string ProviderCode,
    string? ProviderReference,
    string? ProviderPaymentId,
    decimal? Amount,
    string? CurrencyCode,
    string? RawStatus,
    string? FailureCode,
    string? PaymentMethodRef,
    DateTime OccurredAt,
    PaymentActorType Actor,
    string Source);

public enum SettlementResult
{
    /// <summary>The order moved (or its provider record was updated).</summary>
    Applied,
    /// <summary>The same outcome had already been applied; nothing changed.</summary>
    AlreadyApplied,
    /// <summary>The event does not concern an order in a state that can use it (e.g. failure after success).</summary>
    Ignored,
    /// <summary>Amount or currency differ from the order's frozen price. Nothing was granted.</summary>
    AmountMismatch,
}

public interface IPaymentSettlementService
{
    /// <summary>
    /// Applies a provider-verified charge outcome (from a webhook, a status query or a renewal) to an order atomically:
    /// under a per-order lock, in one database transaction together with the outbox row that guarantees delivery.
    /// <paramref name="webhookEvent"/> (if any) is marked processed in the same transaction.
    /// </summary>
    Task<SettlementResult> ApplyChargeOutcomeAsync(Guid orderId, SettlementInput input, PaymentWebhookEvent? webhookEvent, CancellationToken ct = default);
}

public sealed class PaymentSettlementService : IPaymentSettlementService
{
    private readonly IPaymentStore _store;
    private readonly IUnitOfWork _uow;
    private readonly IPaymentInvoiceService _invoices;
    private readonly IPaymentFulfilmentService _fulfilment;
    private readonly PaymentAuditWriter _audit;
    private readonly BillingNotifier _billing;
    private readonly TimeProvider _clock;
    private readonly ILogger<PaymentSettlementService> _logger;

    public PaymentSettlementService(
        IPaymentStore store, IUnitOfWork uow, IPaymentInvoiceService invoices, IPaymentFulfilmentService fulfilment,
        PaymentAuditWriter audit, BillingNotifier billing, TimeProvider clock, ILogger<PaymentSettlementService> logger)
    {
        _store = store; _uow = uow; _invoices = invoices; _fulfilment = fulfilment; _audit = audit; _billing = billing;
        _clock = clock; _logger = logger;
    }

    public async Task<SettlementResult> ApplyChargeOutcomeAsync(Guid orderId, SettlementInput input, PaymentWebhookEvent? webhookEvent, CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        SettlementResult result;
        PaymentOrder? order;
        var notify = NotifyAfter.None;

        await _uow.BeginTransactionAsync(ct);
        try
        {
            await _uow.AcquireAdvisoryLockAsync(PaymentLocks.ForOrder(orderId), ct);

            order = await _store.GetOrderAsync(orderId, ct);
            if (order is null)
            {
                webhookEvent?.MarkIgnored("order_not_found", null, now);
                await _uow.SaveChangesAsync(ct);
                await _uow.CommitTransactionAsync(ct);
                return SettlementResult.Ignored;
            }

            var charge = await _store.GetChargeForOrderAsync(order.Id, ct);

            switch (input.Kind)
            {
                case PaymentEventKind.PaymentSucceeded:
                    (result, notify) = await ApplySuccessAsync(order, charge, input, webhookEvent, now, ct);
                    break;

                case PaymentEventKind.PaymentFailed:
                    if (order.IsPaid || !order.IsOpen && order.Status != PaymentOrderStatus.Failed)
                    {
                        result = SettlementResult.Ignored; // a failure that arrives after success / cancel / expiry changes nothing
                    }
                    else if (order.Status == PaymentOrderStatus.Failed)
                    {
                        result = SettlementResult.AlreadyApplied;
                    }
                    else
                    {
                        order.MarkFailed(input.FailureCode ?? "payment_failed", now);
                        charge?.Update(PaymentTransactionStatus.Failed, input.RawStatus, input.ProviderPaymentId, input.FailureCode, now);
                        Audit(order, input, PaymentAuditActions.OrderStatusChanged, new { to = order.Status.ToString(), failure = input.FailureCode });
                        notify = NotifyAfter.Failed;
                        result = SettlementResult.Applied;
                    }
                    break;

                case PaymentEventKind.PaymentPending:
                case PaymentEventKind.PaymentProcessing:
                    if (order.IsOpen)
                    {
                        var before = order.Status;
                        if (input.Kind == PaymentEventKind.PaymentProcessing) order.MarkProcessing(now); else order.MarkPending(now);
                        charge?.Update(PaymentTransactionStatus.Pending, input.RawStatus, input.ProviderPaymentId, null, now);
                        result = before == order.Status ? SettlementResult.AlreadyApplied : SettlementResult.Applied;
                        if (result == SettlementResult.Applied)
                        {
                            Audit(order, input, PaymentAuditActions.OrderStatusChanged, new { from = before.ToString(), to = order.Status.ToString() });
                            if (input.Kind == PaymentEventKind.PaymentProcessing) notify = NotifyAfter.Pending;
                        }
                    }
                    else result = SettlementResult.Ignored;
                    break;

                case PaymentEventKind.PaymentCancelled:
                    if (order.IsOpen)
                    {
                        order.Cancel(now);
                        charge?.Update(PaymentTransactionStatus.Cancelled, input.RawStatus, input.ProviderPaymentId, null, now);
                        Audit(order, input, PaymentAuditActions.OrderCancelled, new { by = "provider" });
                        result = SettlementResult.Applied;
                    }
                    else result = order.Status == PaymentOrderStatus.Cancelled ? SettlementResult.AlreadyApplied : SettlementResult.Ignored;
                    break;

                default:
                    result = SettlementResult.Ignored;
                    break;
            }

            if (result == SettlementResult.AmountMismatch)
            {
                webhookEvent?.MarkDeadLetter("amount_or_currency_mismatch", order.Id, now);
            }
            else if (result == SettlementResult.Ignored)
            {
                webhookEvent?.MarkIgnored("not_applicable_in_current_state", order.Id, now);
            }
            else
            {
                webhookEvent?.MarkProcessed(order.Id, now);
            }

            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }

        // After the commit: user notices and the first delivery attempt. Both are best-effort; the outbox guarantees delivery.
        if (order is not null)
        {
            switch (notify)
            {
                case NotifyAfter.Failed: await _billing.PaymentFailedAsync(order.UserId, order.Id, order.OrderNumber, ct); break;
                case NotifyAfter.Pending: await _billing.PaymentPendingAsync(order.UserId, order.Id, order.OrderNumber, ct); break;
            }

            if (result == SettlementResult.Applied && order.IsPaid)
            {
                try { await _fulfilment.FulfilAsync(order.Id, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Immediate delivery failed, the outbox will retry. OrderId={OrderId}", order.Id);
                }
            }
        }

        return result;
    }

    private async Task<(SettlementResult, NotifyAfter)> ApplySuccessAsync(
        PaymentOrder order, PaymentTransaction? charge, SettlementInput input, PaymentWebhookEvent? evt, DateTime now, CancellationToken ct)
    {
        // The provider's own amount must equal the price frozen on the order. Anything else is never granted.
        if (input.Amount is null || string.IsNullOrWhiteSpace(input.CurrencyCode)
            || input.Amount.Value != order.TotalAmount
            || !string.Equals(input.CurrencyCode, order.CurrencyCode, StringComparison.OrdinalIgnoreCase))
        {
            _audit.Write(input.Actor, null, PaymentAuditActions.OrderAmountMismatch, order.Id, null, null,
                new { expected = order.TotalAmount, expectedCurrency = order.CurrencyCode, received = input.Amount, receivedCurrency = input.CurrencyCode, input.Source },
                order.CorrelationId);
            _logger.LogError("Payment amount mismatch, nothing granted. OrderId={OrderId}, Expected={Expected} {Currency}, Received={Received} {ReceivedCurrency}",
                order.Id, order.TotalAmount, order.CurrencyCode, input.Amount, input.CurrencyCode);
            return (SettlementResult.AmountMismatch, NotifyAfter.None);
        }

        if (order.IsPaid)
        {
            charge?.Update(PaymentTransactionStatus.Succeeded, input.RawStatus, input.ProviderPaymentId, null, now, input.PaymentMethodRef);
            return (SettlementResult.AlreadyApplied, NotifyAfter.None);
        }

        try
        {
            order.MarkSucceeded(input.OccurredAt, now);
        }
        catch (DomainException)
        {
            return (SettlementResult.Ignored, NotifyAfter.None);
        }

        charge?.Update(PaymentTransactionStatus.Succeeded, input.RawStatus, input.ProviderPaymentId, null, now, input.PaymentMethodRef);

        var dedupe = $"grant:{order.Id:N}";
        if (!await _store.OutboxExistsAsync(dedupe, ct))
            _store.AddOutbox(PaymentOutboxMessage.GrantEntitlement(order.Id, now));

        await _invoices.EnsureInvoiceAsync(order, charge?.ProviderReference ?? input.ProviderReference, ct);

        Audit(order, input, PaymentAuditActions.OrderSucceeded, new { amount = order.TotalAmount, currency = order.CurrencyCode, input.ProviderPaymentId });
        return (SettlementResult.Applied, NotifyAfter.None);
    }

    private void Audit(PaymentOrder order, SettlementInput input, string action, object details)
        => _audit.Write(input.Actor, null, action, order.Id, null, null, new { details, input.Source }, order.CorrelationId);

    private enum NotifyAfter { None, Failed, Pending }
}
