namespace HudhudNestApi.Application.Admin.DTOs;

/// <summary>A user's paid-plan request waiting for an administrator to confirm payment.</summary>
public sealed record PendingPlanRequestDto(
    Guid RequestId,
    Guid UserId,
    string UserName,
    string? Email,
    string Tier,
    decimal? PriceUsd,
    DateTime RequestedAt);

/// <summary>An owner's featured-placement fee waiting for an administrator to confirm payment.</summary>
public sealed record PendingFeaturedRequestDto(
    Guid TransactionId,
    Guid PropertyId,
    string PropertyTitle,
    Guid OwnerId,
    string OwnerName,
    string? OwnerEmail,
    decimal AmountUsd,
    DateTime RequestedAt);

/// <summary>
/// An owner's listing-extension fee waiting for an administrator to confirm payment. Until QA Phase 13 (P13-D02) these were
/// listed nowhere: an administrator could only confirm one by calling the API with the transaction id by hand.
/// </summary>
public sealed record PendingExtensionRequestDto(
    Guid TransactionId,
    Guid PropertyId,
    string PropertyTitle,
    Guid OwnerId,
    string OwnerName,
    string? OwnerEmail,
    decimal AmountUsd,
    DateTime RequestedAt,
    DateTime? ListingExpiresAt);

/// <summary>An owner's request to pay for ONE listing beyond the free plan's limit, waiting for payment confirmation.</summary>
public sealed record PendingExtraListingRequestDto(
    Guid RequestId,
    Guid UserId,
    string UserName,
    string? Email,
    decimal AmountUsd,
    DateTime RequestedAt);

/// <summary>Everything an administrator has to confirm payment for, in one read.</summary>
public sealed record PendingPaymentRequestsDto(
    IReadOnlyList<PendingPlanRequestDto> Plans,
    IReadOnlyList<PendingFeaturedRequestDto> Featured,
    IReadOnlyList<PendingExtensionRequestDto> Extensions)
{
    /// <summary>Owners waiting to pay for one more listing. Defaulted so existing constructors keep compiling.</summary>
    public IReadOnlyList<PendingExtraListingRequestDto> ExtraListings { get; init; } = [];
}
