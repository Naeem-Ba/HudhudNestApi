namespace HudhudNestApi.Application.ShortStay.DTOs;

public sealed record ShortStayListingSummaryDto(
    Guid Id,
    string Title,
    string AccommodationTypeCode,
    string AccommodationTypeNameAr,
    int Capacity,
    int Bedrooms,
    int Bathrooms,
    decimal? FromPricePerNight,
    string CurrencyCode,
    string? City,
    decimal? Latitude,
    decimal? Longitude,
    bool IsPublished,
    string? MainPhotoUrl,
    double? AverageRating,
    int ReviewCount,
    bool IsTakenDown = false,
    long ViewCount = 0,
    // The governorate: lets a card show its name in the visitor's language whatever level the host picked.
    int? GovernorateId = null,
    // Signed srcset (480/800/1280/1920) of the main photo; null for a legacy photo.
    string? MainPhotoSrcSet = null);

public sealed record ShortStayListingDto(
    Guid Id,
    Guid OwnerId,
    Guid? PropertyId,
    int AccommodationTypeId,
    string AccommodationTypeCode,
    string CurrencyCode,
    string Title,
    string Description,
    int Capacity,
    int Bedrooms,
    int Bathrooms,
    TimeOnly CheckInTime,
    TimeOnly CheckOutTime,
    bool SelfCheckInEnabled,
    bool InstantBookingEnabled,
    bool RequestBookingEnabled,
    // Latitude/Longitude are the caller-visible, already location-visibility-redacted values —
    // null/rounded when LocationVisibility == Approximate and the caller is not authorized to
    // see the exact point. Never redact only in the frontend.
    decimal? Latitude,
    decimal? Longitude,
    int? GovernorateId,
    int? DistrictId,
    int? NeighborhoodId,
    string? City,
    string LocationVisibility,
    string? PoolType,
    string? PoolLocation,
    bool? PoolIsSeasonal,
    bool? PoolIsHeated,
    decimal CleaningFee,
    decimal ExtraGuestFee,
    decimal ExtraBedFee,
    bool AllowsSmoking,
    bool AllowsParties,
    bool AllowsPets,
    TimeOnly? QuietHoursStart,
    TimeOnly? QuietHoursEnd,
    string? CustomRulesText,
    int CancellationFreeCancellationDays,
    bool CancellationDepositRefundable,
    string? CancellationCustomTermsText,
    // Security audit finding (2026-09-18): this was missing entirely, so the edit form had no
    // way to read the current value back and echo it unchanged on save -- see
    // UpdateShortStayListingCommandHandler's doc comment on the same finding.
    decimal? DepositPercentage,
    bool IsPublished,
    DateTime? PublishedAt,
    IReadOnlyList<RoomTypeDto> RoomTypes,
    IReadOnlyList<string> PhotoUrls,
    IReadOnlyList<Guid> AmenityIds,
    bool IsTakenDown = false,
    string? TakenDownReason = null,
    long ViewCount = 0,
    // The catalog place; null for a caller who may not see the exact point of an Approximate listing (a street would give it away).
    int? LocationId = null,
    string PetsPolicy = "NotAllowed",
    // The office the listing was published under (attribution only).
    Guid? AgencyId = null,
    // Name, link and logo of that office when it is active; null for an independent host or an inactive office.
    ShortStayAgencyBadgeDto? Agency = null,
    // Signed srcset per photo, parallel to PhotoUrls; null entries are legacy photos.
    IReadOnlyList<string?>? PhotoSrcSets = null);

/// <summary>The office card of a short-stay listing page (the same data the property page shows).</summary>
public sealed record ShortStayAgencyBadgeDto(string Name, string Slug, string? LogoUrl, bool IsVerified);
