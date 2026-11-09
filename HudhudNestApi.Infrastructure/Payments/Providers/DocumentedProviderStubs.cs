using HudhudNestApi.Application.Payments.Providers;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Infrastructure.Payments.Providers;

/// <summary>
/// Placeholder for a real gateway whose adapter has NOT been written. It exists so the administrator can see the
/// candidate, its documented status, and why it cannot be switched on yet — and so adding the real adapter later means
/// replacing one class, not touching the payment engine.
///
/// Every operation fails with "not_implemented" and the capability report says IsImplemented = false, which keeps the
/// provider out of every customer-facing list no matter what an administrator configures. No API shape is invented here:
/// the endpoints, fields and signature scheme come from the provider's official documentation when someone with a
/// signed merchant agreement writes the adapter (see docs/PAYMENT_PROVIDER_COMPARISON.md).
/// </summary>
public abstract class UnimplementedProvider : IPaymentProvider
{
    public abstract string Code { get; }
    public abstract string DisplayName { get; }
    protected abstract string Status { get; }

    public PaymentEnvironment Environment => PaymentEnvironment.Production;

    public Task<ProviderCapabilities> GetCapabilitiesAsync(CancellationToken ct = default)
        => Task.FromResult(new ProviderCapabilities(
            IsImplemented: false, HostedCheckout: false, Cards: false, Wallets: false, QrCode: false, Webhooks: false,
            RecurringPayments: false, Refunds: false, PartialRefunds: false, Currencies: [], Countries: [], Notes: Status));

    public Task<ProviderResult<CheckoutSession>> CreateCheckoutSessionAsync(CheckoutSessionRequest request, CancellationToken ct = default)
        => Task.FromResult(ProviderResult<CheckoutSession>.Fail("not_implemented", $"{DisplayName} adapter is not implemented."));

    public Task<ProviderResult<ProviderPaymentStatus>> GetPaymentStatusAsync(string providerReference, CancellationToken ct = default)
        => Task.FromResult(ProviderResult<ProviderPaymentStatus>.Fail("not_implemented"));

    public Task<WebhookVerification> VerifyWebhookAsync(WebhookRequest request, CancellationToken ct = default)
        => Task.FromResult(WebhookVerification.Invalid("not_implemented"));

    public Task<ProviderResult<RefundOutcome>> ProcessRefundAsync(ProviderRefundRequest request, CancellationToken ct = default)
        => Task.FromResult(ProviderResult<RefundOutcome>.Fail("not_implemented"));

    public Task<ProviderResult<bool>> CancelSubscriptionAsync(string providerSubscriptionReference, CancellationToken ct = default)
        => Task.FromResult(ProviderResult<bool>.Fail("not_implemented"));
}

public sealed class StripeProviderStub : UnimplementedProvider
{
    public override string Code => "stripe";
    public override string DisplayName => "Stripe";
    protected override string Status =>
        "Adapter not written. Stripe does not onboard merchants established in Syria and lists Syria among unsupported/restricted jurisdictions; " +
        "usable only if a legal entity in a supported country (e.g. Germany) receives the money. Needs legal clearance first.";
}

public sealed class MollieProviderStub : UnimplementedProvider
{
    public override string Code => "mollie";
    public override string DisplayName => "Mollie";
    protected override string Status =>
        "Adapter not written. Merchant eligibility for a Syrian-registered company is NOT verified from official sources; " +
        "Mollie serves European merchants. Needs written confirmation from Mollie before any work.";
}

public sealed class PayTabsProviderStub : UnimplementedProvider
{
    public override string Code => "paytabs";
    public override string DisplayName => "PayTabs";
    protected override string Status =>
        "Adapter not written. PayTabs operates regional endpoints; Syria is not among its published regions. " +
        "Needs written confirmation of eligibility and the settlement country before any work.";
}

public sealed class EcashProviderStub : UnimplementedProvider
{
    public override string Code => "ecash";
    public override string DisplayName => "ecash (local wallet)";
    protected override string Status =>
        "Adapter not written. No official public API documentation could be verified, so no API is assumed. " +
        "A licensed local provider needs a signed merchant agreement and the provider's own integration documents.";
}
