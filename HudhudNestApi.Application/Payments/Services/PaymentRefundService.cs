using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Payments.Dtos;
using HudhudNestApi.Application.Payments.Providers;
using HudhudNestApi.Application.Plans.Services;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Payments.Entities;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Application.Payments.Services;

public interface IPaymentRefundService
{
    Task<PaymentRefundDto> RequestAsCustomerAsync(Guid userId, Guid orderId, string reason, CancellationToken ct = default);
    Task<IReadOnlyList<PaymentRefundDto>> GetMineAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Opens a full-refund request for a paid order that could not be delivered. Adds to the current unit of work; never throws for "already open".</summary>
    Task RaiseSystemRefundAsync(PaymentOrder order, string reason, CancellationToken ct = default);

    Task<PaymentRefundDto> RequestAsAdminAsync(Guid adminId, Guid orderId, decimal? amount, string reason, CancellationToken ct = default);
    Task<PaymentRefundDto> ApproveAsync(Guid adminId, Guid refundId, string? note, CancellationToken ct = default);
    Task<PaymentRefundDto> RejectAsync(Guid adminId, Guid refundId, string? note, CancellationToken ct = default);

    /// <summary>Re-sends an approved refund the provider call of which failed.</summary>
    Task<PaymentRefundDto> RetryAsync(Guid adminId, Guid refundId, CancellationToken ct = default);

    /// <summary>A provider webhook reported the final outcome of a refund it accepted earlier.</summary>
    Task<bool> CompleteFromProviderAsync(Guid orderId, string? refundReference, bool succeeded, string? failure, CancellationToken ct = default);
}

public sealed class PaymentRefundService : IPaymentRefundService
{
    private readonly IPaymentStore _store;
    private readonly IUnitOfWork _uow;
    private readonly IPaymentProviderRegistry _registry;
    private readonly IPaymentInvoiceService _invoices;
    private readonly Lazy<IPaymentFulfilmentService> _fulfilment;
    private readonly IPaymentOptionsAccessor _options;
    private readonly PaymentAuditWriter _audit;
    private readonly BillingNotifier _billing;
    private readonly TimeProvider _clock;
    private readonly ILogger<PaymentRefundService> _logger;

    public PaymentRefundService(
        IPaymentStore store, IUnitOfWork uow, IPaymentProviderRegistry registry, IPaymentInvoiceService invoices,
        IServiceProvider services, IPaymentOptionsAccessor options, PaymentAuditWriter audit, BillingNotifier billing,
        TimeProvider clock, ILogger<PaymentRefundService> logger)
    {
        _store = store; _uow = uow; _registry = registry; _invoices = invoices; _options = options; _audit = audit;
        _billing = billing; _clock = clock; _logger = logger;
        // Delivery and refunds reference each other (a failed delivery raises a refund; a refund can take a benefit back).
        _fulfilment = new Lazy<IPaymentFulfilmentService>(() =>
            (IPaymentFulfilmentService)services.GetService(typeof(IPaymentFulfilmentService))!);
    }

    public async Task<PaymentRefundDto> RequestAsCustomerAsync(Guid userId, Guid orderId, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new ValidationException(nameof(reason), "A reason is required.", "REFUND_REASON_REQUIRED");

        var now = _clock.GetUtcNow().UtcDateTime;
        await _uow.BeginTransactionAsync(ct);
        try
        {
            await _uow.AcquireAdvisoryLockAsync(PaymentLocks.ForOrder(orderId), ct);
            var order = await _store.GetOrderForUserAsync(orderId, userId, ct)
                ?? throw new NotFoundException("Order was not found.");

            if (!order.IsPaid || order.Status is not (PaymentOrderStatus.Succeeded or PaymentOrderStatus.PartiallyRefunded))
                throw new ConflictException("Only a paid order can be refunded.", "REFUND_ORDER_NOT_REFUNDABLE");
            if (now > order.PaidAt!.Value.AddDays(_options.Value.RefundRequestWindowDays))
                throw new ConflictException("The refund request window has closed. Contact support.", "REFUND_WINDOW_CLOSED");

            var amount = await RefundableNowAsync(order, ct);
            if (amount <= 0m)
                throw new ConflictException("A refund for this order is already in progress or complete.", "REFUND_ALREADY_OPEN");

            var refund = PaymentRefund.Request(order.Id, amount, order.CurrencyCode, reason, RefundSource.Customer, userId,
                $"customer:{order.Id:N}:{Guid.NewGuid():N}", now);
            _store.AddRefund(refund);
            _audit.Write(PaymentActorType.Customer, userId, PaymentAuditActions.RefundRequested, order.Id, refund.Id, null,
                new { amount, reason = refund.Reason }, order.CorrelationId);
            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
            return Map(refund, order.OrderNumber);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }
    }

    public async Task<IReadOnlyList<PaymentRefundDto>> GetMineAsync(Guid userId, CancellationToken ct = default)
    {
        var refunds = await _store.GetRefundsForUserAsync(userId, ct);
        var result = new List<PaymentRefundDto>(refunds.Count);
        foreach (var r in refunds)
            result.Add(Map(r, (await _store.GetOrderAsync(r.OrderId, ct))?.OrderNumber ?? string.Empty));
        return result;
    }

    public async Task RaiseSystemRefundAsync(PaymentOrder order, string reason, CancellationToken ct = default)
    {
        var key = $"system:{order.Id:N}:undelivered";
        if (await _store.GetRefundByIdempotencyKeyAsync(key, ct) is not null) return;
        var now = _clock.GetUtcNow().UtcDateTime;
        var refund = PaymentRefund.Request(order.Id, order.RefundableAmount, order.CurrencyCode, reason, RefundSource.System, null, key, now);
        _store.AddRefund(refund);
        _audit.Write(PaymentActorType.System, null, PaymentAuditActions.RefundRequested, order.Id, refund.Id, null,
            new { amount = refund.Amount, reason = refund.Reason }, order.CorrelationId);
    }

    public async Task<PaymentRefundDto> RequestAsAdminAsync(Guid adminId, Guid orderId, decimal? amount, string reason, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new ValidationException(nameof(reason), "A reason is required.", "REFUND_REASON_REQUIRED");

        var now = _clock.GetUtcNow().UtcDateTime;
        PaymentRefund refund;
        PaymentOrder order;
        await _uow.BeginTransactionAsync(ct);
        try
        {
            await _uow.AcquireAdvisoryLockAsync(PaymentLocks.ForOrder(orderId), ct);
            order = await _store.GetOrderAsync(orderId, ct) ?? throw new NotFoundException("Order was not found.");
            if (!order.IsPaid || order.Status == PaymentOrderStatus.Refunded)
                throw new ConflictException("Only a paid, not fully refunded order can be refunded.", "REFUND_ORDER_NOT_REFUNDABLE");

            var available = await RefundableNowAsync(order, ct);
            var wanted = amount ?? available;
            if (wanted <= 0m || wanted > available)
                throw new ValidationException(nameof(amount), "The amount exceeds what can still be refunded.", "REFUND_AMOUNT_INVALID");

            refund = PaymentRefund.Request(order.Id, wanted, order.CurrencyCode, reason, RefundSource.Admin, adminId,
                $"admin:{order.Id:N}:{Guid.NewGuid():N}", now);
            _store.AddRefund(refund);
            _audit.Write(PaymentActorType.Admin, adminId, PaymentAuditActions.RefundRequested, order.Id, refund.Id, null,
                new { amount = wanted, reason = refund.Reason }, order.CorrelationId);
            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }

        // The administrator who raises it is the one who decides: approve and send it in the same call.
        return await ApproveAsync(adminId, refund.Id, "Raised by administrator", ct);
    }

    public async Task<PaymentRefundDto> ApproveAsync(Guid adminId, Guid refundId, string? note, CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        PaymentRefund refund;
        PaymentOrder order;
        await _uow.BeginTransactionAsync(ct);
        try
        {
            refund = await _store.GetRefundAsync(refundId, ct) ?? throw new NotFoundException("Refund was not found.");
            await _uow.AcquireAdvisoryLockAsync(PaymentLocks.ForOrder(refund.OrderId), ct);
            refund = await _store.GetRefundAsync(refundId, ct) ?? refund;
            order = await _store.GetOrderAsync(refund.OrderId, ct) ?? throw new NotFoundException("Order was not found.");

            if (refund.Status != RefundStatus.Requested)
                throw new ConflictException($"This refund is already {refund.Status}.", "REFUND_ALREADY_DECIDED");
            if (!order.IsPaid || refund.Amount > order.RefundableAmount)
                throw new ConflictException("The refund exceeds what the order can still give back.", "REFUND_AMOUNT_INVALID");

            refund.Approve(adminId, note, now);
            order.MarkRefundPending(now);
            _audit.Write(PaymentActorType.Admin, adminId, PaymentAuditActions.RefundApproved, order.Id, refund.Id, null, new { note }, order.CorrelationId);
            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }

        return await SendToProviderAsync(refund.Id, order.Id, ct);
    }

    public async Task<PaymentRefundDto> RetryAsync(Guid adminId, Guid refundId, CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var refund = await _store.GetRefundAsync(refundId, ct) ?? throw new NotFoundException("Refund was not found.");
        try { refund.RetryAfterFailure(now); }
        catch (DomainException ex) { throw new ConflictException(ex.Message, "REFUND_NOT_RETRYABLE"); }
        var order = await _store.GetOrderAsync(refund.OrderId, ct) ?? throw new NotFoundException("Order was not found.");
        order.MarkRefundPending(now);
        _audit.Write(PaymentActorType.Admin, adminId, PaymentAuditActions.RefundApproved, order.Id, refund.Id, null, new { retry = true }, order.CorrelationId);
        await _uow.SaveChangesAsync(ct);
        return await SendToProviderAsync(refund.Id, order.Id, ct);
    }

    public async Task<PaymentRefundDto> RejectAsync(Guid adminId, Guid refundId, string? note, CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var refund = await _store.GetRefundAsync(refundId, ct) ?? throw new NotFoundException("Refund was not found.");
        var order = await _store.GetOrderAsync(refund.OrderId, ct) ?? throw new NotFoundException("Order was not found.");
        try { refund.Reject(adminId, note, now); }
        catch (DomainException ex) { throw new ConflictException(ex.Message, "REFUND_ALREADY_DECIDED"); }
        _audit.Write(PaymentActorType.Admin, adminId, PaymentAuditActions.RefundRejected, order.Id, refund.Id, null, new { note }, order.CorrelationId);
        await _uow.SaveChangesAsync(ct);
        return Map(refund, order.OrderNumber);
    }

    private async Task<PaymentRefundDto> SendToProviderAsync(Guid refundId, Guid orderId, CancellationToken ct)
    {
        var refund = (await _store.GetRefundAsync(refundId, ct))!;
        var order = (await _store.GetOrderAsync(orderId, ct))!;
        var charge = await _store.GetChargeForOrderAsync(orderId, ct);
        var provider = order.ProviderCode is null ? null : _registry.Find(order.ProviderCode);
        var now = _clock.GetUtcNow().UtcDateTime;

        if (provider is null || charge is null)
        {
            await FailRefundAsync(refund, order, "provider_unavailable", now, ct);
            return Map(refund, order.OrderNumber);
        }

        var result = await provider.ProcessRefundAsync(new ProviderRefundRequest(
            charge.ProviderReference, charge.ProviderPaymentId, refund.Amount, refund.CurrencyCode, refund.IdempotencyKey, refund.Reason), ct);

        if (!result.Succeeded || result.Value is null)
        {
            await FailRefundAsync(refund, order, result.ErrorCode ?? "provider_refused", now, ct);
            return Map(refund, order.OrderNumber);
        }

        if (!result.Value.Settled)
        {
            refund.SetProviderReference(result.Value.RefundReference, now);
            await _uow.SaveChangesAsync(ct); // stays Approved until the provider's refund webhook arrives
            return Map(refund, order.OrderNumber);
        }

        await CompleteAsync(order.Id, refund.Id, result.Value.RefundReference, ct);
        return Map((await _store.GetRefundAsync(refundId, ct))!, order.OrderNumber);
    }

    public async Task<bool> CompleteFromProviderAsync(Guid orderId, string? refundReference, bool succeeded, string? failure, CancellationToken ct = default)
    {
        var refund = !string.IsNullOrEmpty(refundReference) ? await _store.GetRefundByProviderReferenceAsync(refundReference, ct) : null;
        refund ??= (await _store.GetRefundsForOrderAsync(orderId, ct)).FirstOrDefault(r => r.Status == RefundStatus.Approved);
        if (refund is null || refund.OrderId != orderId) return false;

        if (succeeded)
        {
            await CompleteAsync(orderId, refund.Id, refundReference ?? refund.ProviderRefundReference ?? "provider", ct);
            return true;
        }

        var order = (await _store.GetOrderAsync(orderId, ct))!;
        await FailRefundAsync(refund, order, failure ?? "provider_refund_failed", _clock.GetUtcNow().UtcDateTime, ct);
        return true;
    }

    private async Task CompleteAsync(Guid orderId, Guid refundId, string providerReference, CancellationToken ct)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        PaymentOrder order;
        PaymentRefund refund;
        await _uow.BeginTransactionAsync(ct);
        try
        {
            await _uow.AcquireAdvisoryLockAsync(PaymentLocks.ForOrder(orderId), ct);
            refund = (await _store.GetRefundAsync(refundId, ct))!;
            order = (await _store.GetOrderAsync(orderId, ct))!;
            if (refund.Status == RefundStatus.Succeeded)
            {
                await _uow.CommitTransactionAsync(ct);
                return;
            }

            refund.MarkSucceeded(providerReference, now);
            order.ApplyRefund(refund.Amount, now);
            _store.AddTransaction(PaymentTransaction.Open(order.Id, PaymentTransactionKind.Refund, order.ProviderCode ?? "unknown",
                providerReference.Length > 120 ? providerReference[..120] : providerReference, refund.Amount, refund.CurrencyCode, null, now));
            await _invoices.IssueCreditNoteAsync(order, refund, ct);
            if (order.Status == PaymentOrderStatus.Refunded) await _fulfilment.Value.RevokeAsync(order.Id, ct);
            _audit.Write(PaymentActorType.System, null, PaymentAuditActions.RefundSucceeded, order.Id, refund.Id, null,
                new { amount = refund.Amount, order = order.Status.ToString() }, order.CorrelationId);
            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }

        await _billing.PaymentRefundedAsync(order.UserId, order.Id, refund.Id, order.OrderNumber, refund.Amount, refund.CurrencyCode, ct);
    }

    private async Task FailRefundAsync(PaymentRefund refund, PaymentOrder order, string reason, DateTime now, CancellationToken ct)
    {
        refund.MarkFailed(reason, now);
        order.RestoreAfterRefundOutcome(now);
        _audit.Write(PaymentActorType.System, null, PaymentAuditActions.RefundFailed, order.Id, refund.Id, null, new { reason }, order.CorrelationId);
        await _uow.SaveChangesAsync(ct);
        _logger.LogWarning("Refund failed. RefundId={RefundId}, OrderId={OrderId}, Reason={Reason}", refund.Id, order.Id, reason);
    }

    private async Task<decimal> RefundableNowAsync(PaymentOrder order, CancellationToken ct)
    {
        var open = (await _store.GetRefundsForOrderAsync(order.Id, ct))
            .Where(r => r.Status is RefundStatus.Requested or RefundStatus.Approved)
            .Sum(r => r.Amount);
        return Math.Max(0m, order.RefundableAmount - open);
    }

    private static PaymentRefundDto Map(PaymentRefund r, string orderNumber)
        => new(r.Id, r.OrderId, orderNumber, r.Amount, r.CurrencyCode, r.Status.ToString(), r.Source.ToString(), r.Reason,
            r.DecisionNote, r.FailureReason, r.CreatedAt, r.ProcessedAt);
}
