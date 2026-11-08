namespace HudhudNestApi.Application.Payments;

/// <summary>
/// The payment system (or the provider behind it) cannot take this request right now. Mapped to HTTP 503 with a stable
/// code, so the client can say "payments are not available" instead of showing a generic failure — and so a provider
/// outage is never reported as a failed or successful payment.
/// </summary>
public sealed class PaymentUnavailableException : Exception
{
    public const string Disabled = "PAYMENTS_DISABLED";
    public const string ProviderUnavailable = "PAYMENT_PROVIDER_UNAVAILABLE";

    public PaymentUnavailableException(string message, string code) : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}
