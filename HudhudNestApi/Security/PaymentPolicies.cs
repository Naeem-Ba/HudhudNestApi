namespace HudhudNestApi.Security;

/// <summary>
/// Authorization policy names for the payment back office. Both resolve to the Admin role today. They are separate
/// names on purpose: giving finance staff a read-only role, or a "finance admin" who alone may decide refunds, is a
/// change to the two registrations in JwtAuthenticationRegistration — no controller changes.
/// </summary>
public static class PaymentPolicies
{
    /// <summary>See transactions, subscriptions, refunds, webhooks, reports.</summary>
    public const string Read = "Payments.Read";

    /// <summary>Change anything: decide refunds, configure providers, re-sync, reprocess, add notes.</summary>
    public const string Manage = "Payments.Manage";
}
