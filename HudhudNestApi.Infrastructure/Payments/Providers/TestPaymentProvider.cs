using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using HudhudNestApi.Application.Payments.Providers;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Infrastructure.Payments.Providers;

/// <summary>
/// Sandbox provider. It takes no money and talks to nobody — it exists so every part of the payment pipeline (checkout,
/// signed webhooks, replay protection, refunds, renewals) can be developed and tested without a real gateway.
///
/// It is NOT a shortcut around the pipeline: payment results arrive as HMAC-signed notifications that pass the same
/// verification, de-duplication and settlement code a real provider's would. Production refuses it twice: the registry
/// rejects it by environment name, and the startup validator refuses to boot with it enabled.
///
/// Signing secret: Payments:Providers:test:WebhookSecret when configured, otherwise a random per-process secret, so
/// nothing outside this process can forge a notification even without configuration.
/// </summary>
public sealed class TestPaymentProvider : IRecurringPaymentProvider
{
    public const string ProviderCode = "test";
    public const string SignatureHeader = "X-Test-Signature";
    public static readonly TimeSpan SignatureTolerance = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly byte[] _secret;
    private readonly ConcurrentDictionary<string, TestPayment> _payments = new();

    public TestPaymentProvider(IConfiguration configuration)
    {
        var configured = configuration["Payments:Providers:test:WebhookSecret"];
        _secret = string.IsNullOrWhiteSpace(configured)
            ? RandomNumberGenerator.GetBytes(32)
            : Encoding.UTF8.GetBytes(configured);
    }

    public string Code => ProviderCode;
    public string DisplayName => "Sandbox (test payments)";
    public PaymentEnvironment Environment => PaymentEnvironment.Sandbox;

    public Task<ProviderCapabilities> GetCapabilitiesAsync(CancellationToken ct = default)
        => Task.FromResult(new ProviderCapabilities(
            IsImplemented: true, HostedCheckout: true, Cards: false, Wallets: false, QrCode: false, Webhooks: true,
            RecurringPayments: true, Refunds: true, PartialRefunds: true,
            Currencies: ["USD", "EUR", "SYP"], Countries: [],
            Notes: "Sandbox only. No money moves. Refused in Production."));

    public Task<ProviderResult<CheckoutSession>> CreateCheckoutSessionAsync(CheckoutSessionRequest request, CancellationToken ct = default)
    {
        var reference = "test_cs_" + Guid.NewGuid().ToString("N");
        _payments[reference] = new TestPayment(request.OrderId, request.Amount, request.CurrencyCode, PaymentEventKind.PaymentPending);

        string? url = null;
        if (Uri.TryCreate(request.SuccessUrl, UriKind.Absolute, out var success))
            url = $"{success.GetLeftPart(UriPartial.Authority)}/payments/sandbox/{request.OrderId}";

        return Task.FromResult(ProviderResult<CheckoutSession>.Ok(new CheckoutSession(reference, url, request.ExpiresAt)));
    }

    public Task<ProviderResult<ProviderPaymentStatus>> GetPaymentStatusAsync(string providerReference, CancellationToken ct = default)
    {
        if (!_payments.TryGetValue(providerReference, out var p))
            return Task.FromResult(ProviderResult<ProviderPaymentStatus>.Fail("unknown_reference", "Unknown sandbox payment."));

        return Task.FromResult(ProviderResult<ProviderPaymentStatus>.Ok(new ProviderPaymentStatus(
            providerReference, p.Kind, p.Amount, p.Currency, "test_pay_" + p.OrderId.ToString("N")[..12], p.Kind.ToString(), p.FailureCode, null)));
    }

    public Task<WebhookVerification> VerifyWebhookAsync(WebhookRequest request, CancellationToken ct = default)
    {
        var header = request.Headers.FirstOrDefault(h => string.Equals(h.Key, SignatureHeader, StringComparison.OrdinalIgnoreCase)).Value;
        if (string.IsNullOrWhiteSpace(header)) return Task.FromResult(WebhookVerification.Invalid("missing_signature"));

        long? timestamp = null;
        string? signature = null;
        foreach (var part in header.Split(','))
        {
            var kv = part.Split('=', 2);
            if (kv.Length != 2) continue;
            if (kv[0].Trim() == "t" && long.TryParse(kv[1], NumberStyles.None, CultureInfo.InvariantCulture, out var t)) timestamp = t;
            else if (kv[0].Trim() == "v1") signature = kv[1].Trim();
        }
        if (timestamp is null || string.IsNullOrEmpty(signature)) return Task.FromResult(WebhookVerification.Invalid("malformed_signature"));

        // Anti-replay, part 1: a signed body cannot be re-sent days later.
        var sentAt = DateTimeOffset.FromUnixTimeSeconds(timestamp.Value).UtcDateTime;
        if (Math.Abs((request.ReceivedAt - sentAt).TotalSeconds) > SignatureTolerance.TotalSeconds)
            return Task.FromResult(WebhookVerification.Invalid("timestamp_out_of_tolerance"));

        var expected = Sign(timestamp.Value, request.RawBody);
        byte[] provided;
        try { provided = Convert.FromHexString(signature); }
        catch (FormatException) { return Task.FromResult(WebhookVerification.Invalid("malformed_signature")); }
        if (!CryptographicOperations.FixedTimeEquals(expected, provided))
            return Task.FromResult(WebhookVerification.Invalid("bad_signature"));

        TestEventBody? body;
        try { body = JsonSerializer.Deserialize<TestEventBody>(request.RawBody, Json); }
        catch (JsonException) { return Task.FromResult(WebhookVerification.Invalid("malformed_body")); }
        if (body is null || string.IsNullOrWhiteSpace(body.Id) || string.IsNullOrWhiteSpace(body.Type))
            return Task.FromResult(WebhookVerification.Invalid("malformed_body"));

        var kind = body.Type switch
        {
            "payment.succeeded" => PaymentEventKind.PaymentSucceeded,
            "payment.failed" => PaymentEventKind.PaymentFailed,
            "payment.cancelled" => PaymentEventKind.PaymentCancelled,
            "payment.pending" => PaymentEventKind.PaymentPending,
            "refund.succeeded" => PaymentEventKind.RefundSucceeded,
            "refund.failed" => PaymentEventKind.RefundFailed,
            "payment.disputed" => PaymentEventKind.Disputed,
            _ => PaymentEventKind.Unknown,
        };

        return Task.FromResult(WebhookVerification.Valid(new ParsedPaymentEvent(
            body.Id, body.Type, kind, body.Reference, body.PaymentId, body.OrderId, body.Amount, body.Currency,
            body.FailureCode, body.RefundReference, body.OccurredAt, body.PaymentMethodRef)));
    }

    public Task<ProviderResult<RefundOutcome>> ProcessRefundAsync(ProviderRefundRequest request, CancellationToken ct = default)
    {
        // Deterministic from the idempotency key: asking twice returns the same refund, like a real provider.
        var reference = "test_rf_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.IdempotencyKey)))[..16].ToLowerInvariant();
        return Task.FromResult(ProviderResult<RefundOutcome>.Ok(new RefundOutcome(reference, Settled: true)));
    }

    public Task<ProviderResult<bool>> CancelSubscriptionAsync(string providerSubscriptionReference, CancellationToken ct = default)
        => Task.FromResult(ProviderResult<bool>.Ok(true));

    public Task<ProviderResult<RecurringChargeOutcome>> ChargeStoredMethodAsync(RecurringChargeRequest request, CancellationToken ct = default)
    {
        var reference = "test_rc_" + Guid.NewGuid().ToString("N");
        // A stored sandbox method that contains "fail" always declines, so renewal-failure paths can be tested.
        var declines = request.PaymentMethodRef.Contains("fail", StringComparison.OrdinalIgnoreCase);
        var kind = declines ? PaymentEventKind.PaymentFailed : PaymentEventKind.PaymentSucceeded;
        _payments[reference] = new TestPayment(request.OrderId, request.Amount, request.CurrencyCode, kind, declines ? "card_declined" : null);
        return Task.FromResult(ProviderResult<RecurringChargeOutcome>.Ok(new RecurringChargeOutcome(reference, kind, declines ? "card_declined" : null)));
    }

    // ── sandbox simulation (used only by ISandboxPaymentSimulator) ──────────────────────────────

    /// <summary>The state the sandbox "server" holds for a reference, or null when this process never issued it.</summary>
    internal (Guid OrderId, decimal Amount, string Currency)? Lookup(string reference)
        => _payments.TryGetValue(reference, out var p) ? (p.OrderId, p.Amount, p.Currency) : null;

    internal void Record(string reference, PaymentEventKind kind, string? failureCode)
    {
        if (_payments.TryGetValue(reference, out var p))
            _payments[reference] = p with { Kind = kind, FailureCode = failureCode };
    }

    /// <summary>Builds a notification body and the matching signature header exactly as the sandbox server would send it.</summary>
    internal (string Body, string SignatureHeaderValue) BuildSignedEvent(object payload, DateTime now)
    {
        var body = JsonSerializer.Serialize(payload, Json);
        var t = new DateTimeOffset(now, TimeSpan.Zero).ToUnixTimeSeconds();
        return (body, $"t={t},v1={Convert.ToHexString(Sign(t, body)).ToLowerInvariant()}");
    }

    private byte[] Sign(long timestamp, string body)
        => HMACSHA256.HashData(_secret, Encoding.UTF8.GetBytes($"{timestamp}.{body}"));

    private sealed record TestPayment(Guid OrderId, decimal Amount, string Currency, PaymentEventKind Kind, string? FailureCode = null);

    private sealed record TestEventBody(
        string Id, string Type, string? Reference, string? PaymentId, Guid? OrderId, decimal? Amount, string? Currency,
        string? FailureCode, string? RefundReference, DateTime? OccurredAt, string? PaymentMethodRef);
}
