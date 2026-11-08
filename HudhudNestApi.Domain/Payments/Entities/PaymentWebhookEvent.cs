using HudhudNestApi.Domain.Common.Entities;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Domain.Payments.Entities;

/// <summary>
/// A provider notification that passed signature verification, stored before it is acted on. The pair
/// (ProviderCode, ProviderEventId) is unique, which is what makes duplicate and replayed deliveries harmless.
/// Only verified events are stored: an unauthenticated request must not be able to fill the table.
/// </summary>
public sealed class PaymentWebhookEvent : BaseEntity
{
    public const int MaxAttempts = 8;

    private PaymentWebhookEvent() { }

    public string ProviderCode { get; private set; } = string.Empty;
    public string ProviderEventId { get; private set; } = string.Empty;
    public string EventType { get; private set; } = string.Empty;
    public string PayloadHash { get; private set; } = string.Empty;

    /// <summary>The raw body (capped). Providers do not put secrets or card data in webhook bodies.</summary>
    public string Payload { get; private set; } = string.Empty;
    /// <summary>The event as the adapter understood it (JSON of ParsedPaymentEvent); retries run from this, not from the signed body.</summary>
    public string NormalizedEvent { get; private set; } = string.Empty;
    public WebhookEventStatus Status { get; private set; } = WebhookEventStatus.Received;
    public int Attempts { get; private set; }
    public DateTime NextAttemptAt { get; private set; }
    public string? LastError { get; private set; }
    public DateTime ReceivedAt { get; private set; }
    public DateTime? ProcessedAt { get; private set; }
    public Guid? OrderId { get; private set; }
    public string? CorrelationId { get; private set; }

    public static PaymentWebhookEvent Receive(
        string providerCode, string providerEventId, string eventType, string payloadHash, string payload,
        string normalizedEvent, string? correlationId, DateTime utcNow)
        => new()
        {
            ProviderCode = providerCode,
            ProviderEventId = providerEventId,
            EventType = eventType.Length > 100 ? eventType[..100] : eventType,
            PayloadHash = payloadHash,
            Payload = payload.Length > 32_000 ? payload[..32_000] : payload,
            NormalizedEvent = normalizedEvent,
            CorrelationId = correlationId,
            ReceivedAt = utcNow,
            NextAttemptAt = utcNow,
            CreatedAt = utcNow,
            UpdatedAt = utcNow,
        };

    public bool IsFinal => Status is WebhookEventStatus.Processed or WebhookEventStatus.Ignored;

    public void MarkProcessed(Guid? orderId, DateTime utcNow)
    {
        Status = WebhookEventStatus.Processed;
        OrderId = orderId ?? OrderId;
        ProcessedAt = utcNow;
        LastError = null;
        UpdatedAt = utcNow;
    }

    public void MarkIgnored(string reason, Guid? orderId, DateTime utcNow)
    {
        Status = WebhookEventStatus.Ignored;
        OrderId = orderId ?? OrderId;
        ProcessedAt = utcNow;
        LastError = reason.Length > 500 ? reason[..500] : reason;
        UpdatedAt = utcNow;
    }

    /// <summary>Records a failed attempt and schedules the next one (1 min, 5 min, 30 min, 2 h, 6 h …).</summary>
    public void MarkFailed(string error, Guid? orderId, DateTime utcNow)
    {
        Attempts++;
        OrderId = orderId ?? OrderId;
        LastError = error.Length > 500 ? error[..500] : error;
        Status = Attempts >= MaxAttempts ? WebhookEventStatus.DeadLetter : WebhookEventStatus.Failed;
        NextAttemptAt = utcNow + BackOff(Attempts);
        UpdatedAt = utcNow;
    }

    /// <summary>Verified but not safe to act on (e.g. the amount does not match the order); a human must look.</summary>
    public void MarkDeadLetter(string reason, Guid? orderId, DateTime utcNow)
    {
        Status = WebhookEventStatus.DeadLetter;
        OrderId = orderId ?? OrderId;
        LastError = reason.Length > 500 ? reason[..500] : reason;
        UpdatedAt = utcNow;
    }

    /// <summary>An administrator asks for another go (resets the attempt budget).</summary>
    public void ScheduleReprocess(DateTime utcNow)
    {
        if (IsFinal) return;
        Status = WebhookEventStatus.Failed;
        Attempts = 0;
        NextAttemptAt = utcNow;
        UpdatedAt = utcNow;
    }

    public static TimeSpan BackOff(int attempts) => attempts switch
    {
        <= 1 => TimeSpan.FromMinutes(1),
        2 => TimeSpan.FromMinutes(5),
        3 => TimeSpan.FromMinutes(30),
        4 => TimeSpan.FromHours(2),
        _ => TimeSpan.FromHours(6),
    };
}
