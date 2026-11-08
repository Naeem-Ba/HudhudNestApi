using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Application.Payments.Providers;

/// <summary>
/// The only thing the commercial side (plans, featured listings, subscriptions) knows about a payment provider.
/// Adding a provider means adding one class that implements this interface and registering it; no order,
/// subscription or entitlement code changes.
///
/// Rules every implementation must follow:
///  • never log or return secrets, tokens or card data;
///  • return a failed <see cref="ProviderResult{T}"/> for provider problems instead of throwing, so one provider
///    outage cannot take the checkout down;
///  • never mark anything paid on its own: only a verified webhook (or a status query reconciled by the server) does.
/// </summary>
public interface IPaymentProvider
{
    /// <summary>Stable lowercase code used in URLs and in the database (e.g. "test", "stripe").</summary>
    string Code { get; }

    string DisplayName { get; }

    PaymentEnvironment Environment { get; }

    /// <summary>What this adapter can do today. An adapter that is only a documented stub reports IsImplemented = false.</summary>
    Task<ProviderCapabilities> GetCapabilitiesAsync(CancellationToken ct = default);

    Task<ProviderResult<CheckoutSession>> CreateCheckoutSessionAsync(CheckoutSessionRequest request, CancellationToken ct = default);

    /// <summary>Asks the provider for the real state of a session (used by reconciliation, never by the browser).</summary>
    Task<ProviderResult<ProviderPaymentStatus>> GetPaymentStatusAsync(string providerReference, CancellationToken ct = default);

    /// <summary>Authenticates a webhook call (signature, timestamp tolerance) and parses it. Must not touch the database.</summary>
    Task<WebhookVerification> VerifyWebhookAsync(WebhookRequest request, CancellationToken ct = default);

    Task<ProviderResult<RefundOutcome>> ProcessRefundAsync(ProviderRefundRequest request, CancellationToken ct = default);

    /// <summary>Stops provider-side recurring billing. Adapters without recurring support return a failure with code "not_supported".</summary>
    Task<ProviderResult<bool>> CancelSubscriptionAsync(string providerSubscriptionReference, CancellationToken ct = default);
}

/// <summary>Optional: providers that can charge a stored payment method without the customer present.</summary>
public interface IRecurringPaymentProvider : IPaymentProvider
{
    Task<ProviderResult<RecurringChargeOutcome>> ChargeStoredMethodAsync(RecurringChargeRequest request, CancellationToken ct = default);
}

public sealed record ProviderCapabilities(
    bool IsImplemented,
    bool HostedCheckout,
    bool Cards,
    bool Wallets,
    bool QrCode,
    bool Webhooks,
    bool RecurringPayments,
    bool Refunds,
    bool PartialRefunds,
    IReadOnlyList<string> Currencies,
    IReadOnlyList<string> Countries,
    string? Notes = null);

public sealed record CheckoutSessionRequest(
    Guid OrderId,
    string OrderNumber,
    string Description,
    decimal Amount,
    string CurrencyCode,
    string CorrelationId,
    string SuccessUrl,
    string CancelUrl,
    DateTime ExpiresAt,
    string? CustomerCountry,
    bool StorePaymentMethod);

public sealed record CheckoutSession(
    string ProviderReference,
    string? CheckoutUrl,
    DateTime? ExpiresAt);

public sealed record ProviderPaymentStatus(
    string ProviderReference,
    PaymentEventKind Kind,
    decimal? Amount,
    string? CurrencyCode,
    string? ProviderPaymentId,
    string? RawStatus,
    string? FailureCode,
    DateTime? OccurredAt,
    string? PaymentMethodRef = null);

public sealed record WebhookRequest(
    string RawBody,
    IReadOnlyDictionary<string, string> Headers,
    DateTime ReceivedAt);

public enum PaymentEventKind
{
    Unknown = 0,
    PaymentSucceeded = 1,
    PaymentFailed = 2,
    PaymentPending = 3,
    PaymentProcessing = 4,
    PaymentCancelled = 5,
    RefundSucceeded = 6,
    RefundFailed = 7,
    Disputed = 8,
}

/// <summary>A webhook that was authenticated and understood.</summary>
public sealed record ParsedPaymentEvent(
    string EventId,
    string EventType,
    PaymentEventKind Kind,
    string? ProviderReference,
    string? ProviderPaymentId,
    Guid? OrderId,
    decimal? Amount,
    string? CurrencyCode,
    string? FailureCode,
    string? RefundReference,
    DateTime? OccurredAt,
    string? PaymentMethodRef = null);

public sealed record WebhookVerification(
    bool IsValid,
    string? Reason,
    ParsedPaymentEvent? Event)
{
    public static WebhookVerification Invalid(string reason) => new(false, reason, null);
    public static WebhookVerification Valid(ParsedPaymentEvent parsed) => new(true, null, parsed);
}

public sealed record ProviderRefundRequest(
    string ProviderReference,
    string? ProviderPaymentId,
    decimal Amount,
    string CurrencyCode,
    string IdempotencyKey,
    string Reason);

public sealed record RefundOutcome(string RefundReference, bool Settled);

public sealed record RecurringChargeRequest(
    Guid OrderId,
    string OrderNumber,
    string Description,
    decimal Amount,
    string CurrencyCode,
    string PaymentMethodRef,
    string IdempotencyKey,
    string CorrelationId);

public sealed record RecurringChargeOutcome(
    string ProviderReference,
    PaymentEventKind Kind,
    string? FailureCode);

/// <summary>Uniform result so providers never leak their own exception types into the engine.</summary>
public sealed record ProviderResult<T>(bool Succeeded, T? Value, string? ErrorCode, string? ErrorMessage, bool IsTransient)
{
    public static ProviderResult<T> Ok(T value) => new(true, value, null, null, false);
    public static ProviderResult<T> Fail(string code, string? message = null, bool transient = false) => new(false, default, code, message, transient);
}
