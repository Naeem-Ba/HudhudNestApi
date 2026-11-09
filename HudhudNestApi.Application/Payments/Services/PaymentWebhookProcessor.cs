using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Payments.Providers;
using HudhudNestApi.Domain.Payments.Entities;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Application.Payments.Services;

public enum WebhookReceiveOutcome
{
    /// <summary>Verified, stored and processed (or queued for retry).</summary>
    Accepted,
    /// <summary>Already handled; the provider is told "ok" so it stops resending.</summary>
    Duplicate,
    /// <summary>Signature / timestamp / body check failed. Nothing was stored.</summary>
    Rejected,
    UnknownProvider,
}

public interface IPaymentWebhookProcessor
{
    Task<WebhookReceiveOutcome> ReceiveAsync(string providerCode, string rawBody, IReadOnlyDictionary<string, string> headers, string? correlationId, CancellationToken ct = default);

    /// <summary>Retry entry point: processes a stored event from its normalized form (no signature re-check — it was verified on arrival).</summary>
    Task<bool> ProcessStoredAsync(Guid eventId, CancellationToken ct = default);

    /// <summary>Retries every event whose back-off elapsed. Returns how many succeeded.</summary>
    Task<int> RetryDueAsync(int take, CancellationToken ct = default);

    Task ScheduleReprocessAsync(Guid eventId, Guid adminId, CancellationToken ct = default);
}

/// <summary>
/// Turns a provider notification into state changes, exactly once.
///  1. The adapter authenticates it (signature, timestamp window). A failure stores nothing.
///  2. It is stored under a unique (provider, event id): replays and duplicate deliveries find the earlier row.
///  3. It is applied under the order's lock in one transaction, which also marks the event processed — so an event that
///     was not truly applied is never recorded as done, and a retry later finishes the job.
/// </summary>
public sealed class PaymentWebhookProcessor : IPaymentWebhookProcessor
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    private readonly IPaymentProviderRegistry _registry;
    private readonly IPaymentStore _store;
    private readonly IPaymentSettlementService _settlement;
    private readonly IPaymentRefundService _refunds;
    private readonly IUnitOfWork _uow;
    private readonly PaymentAuditWriter _audit;
    private readonly TimeProvider _clock;
    private readonly ILogger<PaymentWebhookProcessor> _logger;

    public PaymentWebhookProcessor(
        IPaymentProviderRegistry registry, IPaymentStore store, IPaymentSettlementService settlement, IPaymentRefundService refunds,
        IUnitOfWork uow, PaymentAuditWriter audit, TimeProvider clock, ILogger<PaymentWebhookProcessor> logger)
    {
        _registry = registry; _store = store; _settlement = settlement; _refunds = refunds; _uow = uow; _audit = audit; _clock = clock; _logger = logger;
    }

    public async Task<WebhookReceiveOutcome> ReceiveAsync(
        string providerCode, string rawBody, IReadOnlyDictionary<string, string> headers, string? correlationId, CancellationToken ct = default)
    {
        var provider = _registry.Find(providerCode);
        if (provider is null) return WebhookReceiveOutcome.UnknownProvider;

        var now = _clock.GetUtcNow().UtcDateTime;
        WebhookVerification verification;
        try
        {
            verification = await provider.VerifyWebhookAsync(new WebhookRequest(rawBody, headers, now), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Webhook verification threw. Provider={Provider}", provider.Code);
            return WebhookReceiveOutcome.Rejected;
        }

        if (!verification.IsValid || verification.Event is null)
        {
            // Not logged with the body: an attacker controls it.
            _logger.LogWarning("Webhook rejected. Provider={Provider}, Reason={Reason}", provider.Code, verification.Reason);
            return WebhookReceiveOutcome.Rejected;
        }

        var parsed = verification.Event;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawBody)));
        var evt = PaymentWebhookEvent.Receive(provider.Code, parsed.EventId, parsed.EventType, hash, rawBody,
            JsonSerializer.Serialize(parsed, Json), correlationId, now);

        var (stored, created) = await _store.InsertOrGetWebhookEventAsync(evt, ct);
        if (!created)
        {
            if (stored.PayloadHash != hash)
            {
                // Same event id, different content — whatever state the original is in: a replay with tampering, or a
                // provider bug. The original stands untouched; the attempt is recorded.
                _audit.Write(PaymentActorType.Provider, null, PaymentAuditActions.WebhookFailed, stored.OrderId, null, null,
                    new { provider = provider.Code, eventId = parsed.EventId, reason = "payload_changed_for_same_event_id" }, correlationId);
                await _uow.SaveChangesAsync(ct);
                return WebhookReceiveOutcome.Rejected;
            }

            if (stored.IsFinal || stored.Status == WebhookEventStatus.DeadLetter) return WebhookReceiveOutcome.Duplicate;
        }

        await TryProcessAsync(stored, parsed, ct);
        return WebhookReceiveOutcome.Accepted;
    }

    public async Task<bool> ProcessStoredAsync(Guid eventId, CancellationToken ct = default)
    {
        var evt = await _store.GetWebhookEventAsync(eventId, ct);
        if (evt is null || evt.IsFinal) return true;

        ParsedPaymentEvent? parsed;
        try { parsed = JsonSerializer.Deserialize<ParsedPaymentEvent>(evt.NormalizedEvent, Json); }
        catch (JsonException) { parsed = null; }
        if (parsed is null)
        {
            evt.MarkDeadLetter("unreadable_normalized_event", null, _clock.GetUtcNow().UtcDateTime);
            await _uow.SaveChangesAsync(ct);
            return false;
        }

        return await TryProcessAsync(evt, parsed, ct);
    }

    public async Task<int> RetryDueAsync(int take, CancellationToken ct = default)
    {
        var due = await _store.GetDueWebhookEventsAsync(_clock.GetUtcNow().UtcDateTime, take, ct);
        var ok = 0;
        foreach (var evt in due)
            if (await ProcessStoredAsync(evt.Id, ct)) ok++;
        return ok;
    }

    public async Task ScheduleReprocessAsync(Guid eventId, Guid adminId, CancellationToken ct = default)
    {
        var evt = await _store.GetWebhookEventAsync(eventId, ct)
            ?? throw new Common.Exceptions.NotFoundException("Webhook event was not found.");
        if (evt.IsFinal)
            throw new Common.Exceptions.ConflictException("This event was already processed.", "WEBHOOK_ALREADY_PROCESSED");
        evt.ScheduleReprocess(_clock.GetUtcNow().UtcDateTime);
        _audit.Write(PaymentActorType.Admin, adminId, PaymentAuditActions.WebhookReprocessRequested, evt.OrderId, null, null,
            new { evt.ProviderCode, evt.ProviderEventId }, evt.CorrelationId);
        await _uow.SaveChangesAsync(ct);
        await ProcessStoredAsync(eventId, ct);
    }

    private async Task<bool> TryProcessAsync(PaymentWebhookEvent evt, ParsedPaymentEvent parsed, CancellationToken ct)
    {
        try
        {
            await ProcessAsync(evt, parsed, ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Temporary trouble (database, lock timeout…). Keep the event, schedule a retry, never report it as done.
            _logger.LogError(ex, "Webhook processing failed, will retry. Provider={Provider}, EventId={EventId}", evt.ProviderCode, evt.ProviderEventId);
            try
            {
                _store.ResetChangeTracking();
                var fresh = await _store.GetWebhookEventAsync(evt.Id, ct) ?? evt;
                fresh.MarkFailed(ex.GetType().Name + ": " + ex.Message, fresh.OrderId, _clock.GetUtcNow().UtcDateTime);
                _audit.Write(PaymentActorType.Provider, null, PaymentAuditActions.WebhookFailed, fresh.OrderId, null, null,
                    new { provider = fresh.ProviderCode, eventId = fresh.ProviderEventId, attempts = fresh.Attempts, error = ex.GetType().Name }, fresh.CorrelationId);
                await _uow.SaveChangesAsync(ct);
            }
            catch (Exception inner) when (inner is not OperationCanceledException)
            {
                _logger.LogError(inner, "Could not record the webhook failure. EventId={EventId}", evt.ProviderEventId);
            }
            return false;
        }
    }

    private async Task ProcessAsync(PaymentWebhookEvent evt, ParsedPaymentEvent parsed, CancellationToken ct)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var order = await ResolveOrderAsync(evt.ProviderCode, parsed, ct);

        if (order is null)
        {
            // An event for something we never created (another environment, a test ping). Safe to ignore, but visible.
            evt.MarkIgnored("order_not_found", null, now);
            _audit.Write(PaymentActorType.Provider, null, PaymentAuditActions.WebhookProcessed, null, null, null,
                new { provider = evt.ProviderCode, eventId = evt.ProviderEventId, result = "order_not_found" }, evt.CorrelationId);
            await _uow.SaveChangesAsync(ct);
            return;
        }

        if (!string.Equals(order.ProviderCode, evt.ProviderCode, StringComparison.OrdinalIgnoreCase))
        {
            evt.MarkDeadLetter("provider_does_not_match_order", order.Id, now);
            await _uow.SaveChangesAsync(ct);
            return;
        }

        switch (parsed.Kind)
        {
            case PaymentEventKind.RefundSucceeded:
            case PaymentEventKind.RefundFailed:
                {
                    if (!order.IsPaid)
                    {
                        // Out of order: a refund notice before we know the payment. Retry later instead of dropping it.
                        evt.MarkFailed("refund_before_payment_confirmed", order.Id, now);
                        await _uow.SaveChangesAsync(ct);
                        return;
                    }

                    var handled = await _refunds.CompleteFromProviderAsync(order.Id, parsed.RefundReference,
                        parsed.Kind == PaymentEventKind.RefundSucceeded, parsed.FailureCode, ct);
                    if (handled) evt.MarkProcessed(order.Id, now); else evt.MarkIgnored("no_matching_refund_request", order.Id, now);
                    _audit.Write(PaymentActorType.Provider, null, PaymentAuditActions.WebhookProcessed, order.Id, null, null,
                        new { provider = evt.ProviderCode, kind = parsed.Kind.ToString(), handled }, evt.CorrelationId);
                    await _uow.SaveChangesAsync(ct);
                    return;
                }

            case PaymentEventKind.Disputed:
                {
                    await _uow.BeginTransactionAsync(ct);
                    try
                    {
                        await _uow.AcquireAdvisoryLockAsync(PaymentLocks.ForOrder(order.Id), ct);
                        var fresh = (await _store.GetOrderAsync(order.Id, ct))!;
                        if (fresh.IsPaid) fresh.MarkDisputed(now);
                        _audit.Write(PaymentActorType.Provider, null, PaymentAuditActions.OrderStatusChanged, order.Id, null, null,
                            new { to = "Disputed", provider = evt.ProviderCode }, evt.CorrelationId);
                        evt.MarkProcessed(order.Id, now);
                        await _uow.SaveChangesAsync(ct);
                        await _uow.CommitTransactionAsync(ct);
                    }
                    catch
                    {
                        await _uow.RollbackTransactionAsync(ct);
                        throw;
                    }
                    _logger.LogError("Payment dispute opened. OrderId={OrderId}, Provider={Provider}", order.Id, evt.ProviderCode);
                    return;
                }

            case PaymentEventKind.Unknown:
                evt.MarkIgnored("unknown_event_type", order.Id, now);
                await _uow.SaveChangesAsync(ct);
                return;

            default:
                {
                    var input = new SettlementInput(
                        parsed.Kind, evt.ProviderCode, parsed.ProviderReference, parsed.ProviderPaymentId, parsed.Amount, parsed.CurrencyCode,
                        parsed.EventType, parsed.FailureCode, parsed.PaymentMethodRef, parsed.OccurredAt ?? now, PaymentActorType.Provider, "webhook");
                    await _settlement.ApplyChargeOutcomeAsync(order.Id, input, evt, ct);
                    return;
                }
        }
    }

    private async Task<PaymentOrder?> ResolveOrderAsync(string providerCode, ParsedPaymentEvent parsed, CancellationToken ct)
    {
        if (parsed.ProviderReference is { Length: > 0 } reference)
        {
            var byReference = await _store.GetOrderByProviderReferenceAsync(providerCode, reference, ct);
            if (byReference is not null) return byReference;
        }

        // A provider-supplied order id is accepted only as a lookup key: the provider reference above wins, and the
        // amount, currency and provider are all re-checked against the stored order before anything is granted.
        return parsed.OrderId is { } id && id != Guid.Empty ? await _store.GetOrderAsync(id, ct) : null;
    }
}
