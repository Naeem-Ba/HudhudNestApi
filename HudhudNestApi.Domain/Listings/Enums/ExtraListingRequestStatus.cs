namespace HudhudNestApi.Domain.Listings.Enums;

/// <summary>
/// Lifecycle of a request to pay for ONE listing beyond the plan's limit. The numeric values are persisted and referenced
/// by filtered indexes (one Pending request per user) — do not reorder.
/// </summary>
public enum ExtraListingRequestStatus
{
    /// <summary>Asked for; the payment is not confirmed yet. Grants nothing.</summary>
    Pending = 0,

    /// <summary>An administrator confirmed the payment: the owner may publish one more listing.</summary>
    Approved = 1,

    /// <summary>An administrator declined it (payment not received, …).</summary>
    Rejected = 2,

    /// <summary>The paid-for listing was created; the permission is spent.</summary>
    Used = 3,
}
