namespace HudhudNestApi.Application.Listings.ExtraListing;

/// <summary>Stable codes the client translates for why an owner cannot buy one more listing.</summary>
public static class ExtraListingCodes
{
    public const string OfficeMember = "EXTRA_LISTING_OFFICE_MEMBER";
    public const string PaidPlan = "EXTRA_LISTING_PAID_PLAN";
    public const string NoPlan = "EXTRA_LISTING_NO_PLAN";
    public const string HasRoom = "EXTRA_LISTING_HAS_ROOM";
}

/// <summary>
/// What "my listings" needs to decide between "add" and "pay for one more": whether the owner can buy one more listing right now,
/// whether a request already waits for payment confirmation, and how many paid permissions are still unspent.
/// </summary>
public sealed record ExtraListingStatusDto(
    bool CanRequest,
    string? BlockedCode,
    bool HasPendingRequest,
    Guid? PendingRequestId,
    int AvailableCredits,
    decimal PriceUsd,
    int ListingDays,
    int ActiveListings,
    int Limit);

/// <summary>The recorded request; <c>RequestId</c> is the reference the owner quotes on the payment.</summary>
public sealed record ExtraListingQuoteDto(
    Guid RequestId,
    decimal AmountUsd,
    int ListingDays,
    bool IsExistingPendingRequest);
