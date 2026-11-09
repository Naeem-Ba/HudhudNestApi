using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Payments;
using HudhudNestApi.Application.Payments.Providers;
using HudhudNestApi.Application.Payments.Services;
using HudhudNestApi.Infrastructure.Payments.Providers;

namespace HudhudNestApi.Infrastructure.Payments;

/// <inheritdoc cref="ISandboxPaymentSimulator"/>
public sealed class SandboxPaymentSimulator : ISandboxPaymentSimulator
{
    private readonly IPaymentStore _store;
    private readonly IPaymentProviderRegistry _registry;
    private readonly TestPaymentProvider _provider;
    private readonly IPaymentWebhookProcessor _webhooks;
    private readonly TimeProvider _clock;

    public SandboxPaymentSimulator(
        IPaymentStore store, IPaymentProviderRegistry registry, TestPaymentProvider provider,
        IPaymentWebhookProcessor webhooks, TimeProvider clock)
    {
        _store = store; _registry = registry; _provider = provider; _webhooks = webhooks; _clock = clock;
    }

    public async Task<WebhookReceiveResult> SimulateAsync(Guid userId, Guid orderId, SandboxOutcome outcome, CancellationToken ct = default)
    {
        // Production: Find returns null for the sandbox provider, whatever any setting says.
        if (_registry.Find(TestPaymentProvider.ProviderCode) is null)
            throw new NotFoundException("Not found.");

        // Another user's order looks exactly like an unknown one.
        var order = await _store.GetOrderForUserAsync(orderId, userId, ct) ?? throw new NotFoundException("Order not found.");
        if (!string.Equals(order.ProviderCode, TestPaymentProvider.ProviderCode, StringComparison.OrdinalIgnoreCase))
            throw new ConflictException("This order was not created with the sandbox provider.");

        var charge = await _store.GetChargeForOrderAsync(order.Id, ct)
                     ?? throw new ConflictException("The order has no checkout session yet.");

        var now = _clock.GetUtcNow().UtcDateTime;
        var (type, kind, failure) = outcome switch
        {
            SandboxOutcome.Succeeded => ("payment.succeeded", PaymentEventKind.PaymentSucceeded, (string?)null),
            SandboxOutcome.Failed => ("payment.failed", PaymentEventKind.PaymentFailed, "card_declined"),
            _ => ("payment.cancelled", PaymentEventKind.PaymentCancelled, (string?)null),
        };

        _provider.Record(charge.ProviderReference, kind, failure);

        var (body, signature) = _provider.BuildSignedEvent(new
        {
            id = "evt_" + Guid.NewGuid().ToString("N"),
            type,
            reference = charge.ProviderReference,
            paymentId = "test_pay_" + order.Id.ToString("N")[..12],
            orderId = order.Id,
            amount = order.TotalAmount,
            currency = order.CurrencyCode,
            failureCode = failure,
            occurredAt = now,
            paymentMethodRef = outcome == SandboxOutcome.Succeeded && order.AutoRenewRequested ? "test_pm_" + order.Id.ToString("N")[..12] : null,
        }, now);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [TestPaymentProvider.SignatureHeader] = signature };
        var result = await _webhooks.ReceiveAsync(TestPaymentProvider.ProviderCode, body, headers, order.CorrelationId, ct);
        return new WebhookReceiveResult(result.ToString());
    }
}
