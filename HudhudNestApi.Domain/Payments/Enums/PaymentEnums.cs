namespace HudhudNestApi.Domain.Payments.Enums;

/// <summary>
/// Lifecycle of a PaymentOrder. The numeric values are persisted; never reorder or reuse one.
/// The state machine (allowed moves) lives in <see cref="Entities.PaymentOrder"/>.
/// </summary>
public enum PaymentOrderStatus
{
    /// <summary>The server priced the order; no provider session exists yet.</summary>
    Created = 0,
    /// <summary>A provider checkout session exists; the customer has not finished paying.</summary>
    Pending = 1,
    /// <summary>The provider reports the payment is being processed (not final).</summary>
    Processing = 2,
    /// <summary>The provider confirmed the money. The ONLY status that may lead to an entitlement.</summary>
    Succeeded = 3,
    Failed = 4,
    Cancelled = 5,
    /// <summary>No confirmation arrived before ExpiresAt.</summary>
    Expired = 6,
    RefundPending = 7,
    PartiallyRefunded = 8,
    Refunded = 9,
    /// <summary>The provider opened a dispute / chargeback.</summary>
    Disputed = 10,
}

/// <summary>What an order buys. Values are persisted.</summary>
public enum PaymentProductType
{
    PlanSubscription = 0,
    FeaturedListing = 1,
    ListingExtension = 2,
}

public enum BillingInterval
{
    OneTime = 0,
    Monthly = 1,
    Yearly = 2,
}

/// <summary>
/// How the money is collected. ExternalProvider is the only channel implemented; the two store channels
/// exist so entitlements stay unified in the backend when StoreKit / Play Billing are added (see PAYMENT_MOBILE_COMPLIANCE).
/// </summary>
public enum PaymentChannel
{
    ExternalProvider = 0,
    AppleStoreKit = 1,
    GooglePlayBilling = 2,
}

public enum PaymentEnvironment
{
    Sandbox = 0,
    Production = 1,
}

public enum PaymentTransactionKind
{
    Charge = 0,
    Refund = 1,
}

public enum PaymentTransactionStatus
{
    Initiated = 0,
    Pending = 1,
    Succeeded = 2,
    Failed = 3,
    Cancelled = 4,
}

public enum EntitlementStatus
{
    Pending = 0,
    Granted = 1,
    /// <summary>Paid but could not be delivered (e.g. the listing was sold meanwhile). A refund is raised.</summary>
    Failed = 2,
    Revoked = 3,
}

public enum PaymentSubscriptionStatus
{
    Active = 0,
    /// <summary>A renewal charge failed; benefits continue until GraceEndsAt while retries run.</summary>
    PastDue = 1,
    Cancelled = 2,
    Expired = 3,
}

public enum RefundStatus
{
    Requested = 0,
    /// <summary>An administrator approved it; the provider call has not confirmed yet.</summary>
    Approved = 1,
    Succeeded = 2,
    Failed = 3,
    Rejected = 4,
}

public enum RefundSource
{
    Customer = 0,
    Admin = 1,
    System = 2,
}

public enum WebhookEventStatus
{
    Received = 0,
    Processed = 1,
    /// <summary>Processing failed; it will be retried with a back-off.</summary>
    Failed = 2,
    /// <summary>Verified but not actionable (unknown event type or unknown order).</summary>
    Ignored = 3,
    /// <summary>Retries exhausted; needs a human (admin reprocess).</summary>
    DeadLetter = 4,
}

public enum PaymentOutboxType
{
    GrantEntitlement = 0,
}

public enum PaymentOutboxStatus
{
    Pending = 0,
    Processed = 1,
    DeadLetter = 2,
}

public enum PaymentInvoiceKind
{
    Invoice = 0,
    CreditNote = 1,
}

public enum PaymentActorType
{
    System = 0,
    Customer = 1,
    Admin = 2,
    Provider = 3,
}

/// <summary>The customer's authorization for automatic renewal.</summary>
public enum RenewalAuthorizationStatus
{
    None = 0,
    Authorized = 1,
    Revoked = 2,
}
