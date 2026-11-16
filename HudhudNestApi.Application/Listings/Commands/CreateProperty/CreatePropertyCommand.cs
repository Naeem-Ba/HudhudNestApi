using MediatR;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Enums;

namespace HudhudNestApi.Application.Listings.Commands.CreateProperty;

/// <summary>
/// Command to create a new property listing.
/// Returns the new property's Guid ID on success.
///
/// CHANGE: Added ": IRequest&lt;Guid&gt;" — without this MediatR cannot route it.
/// </summary>
public sealed record CreatePropertyCommand(
    Guid OwnerId,
    string Title,
    string Description,
    ListingType ListingType,
    string Street,
    string City,
    string? Region,
    string CountryCode,
    string? PostalCode,

    // Structured location (tech-debt cleanup — see Phase-0 notes). Optional so
    // legacy clients that still only send free-text City/Region keep working.
    int? GovernorateId,
    int? DistrictId,
    // Manual fallback when DistrictId has no matching seeded row for the
    // chosen governorate — see Property.DistrictText.
    string? DistrictText,
    int? NeighborhoodId,
    // Manual fallback when NeighborhoodId has no matching seeded row for the
    // chosen district — see Property.NeighborhoodText.
    string? NeighborhoodText,
    int? PropertyTypeId,
    decimal? Latitude,
    decimal? Longitude,
    decimal? ColdRent,
    decimal? WarmRent,
    decimal? PurchasePrice,
    decimal? Deposit,
    decimal? AdditionalCosts,
    string CurrencyCode,
    int? Rooms,
    decimal? Area,
    int? Floor,
    bool HasBalcony,
    bool HasElevator,
    bool HasParkingSpace,
    HeatingType HeatingType,
    DateTime? AvailableFrom,
    List<Guid>? AmenityIds,

    // نوع الملكية (OwnershipType) — مطلوب للبيع، غير مطلوب للإيجار. القيم الممكنة
    // تعكس السوق السوري (طابو أخضر/حكم محكمة/فراغ جمعية/...) — راجع LegalStatusType.
    LegalStatusType? LegalStatus = null,

    // وحدة المساحة — افتراضياً متر مربع، يطابق المعنى التاريخي لحقل Area.
    AreaUnit AreaUnit = AreaUnit.SquareMeter,

    // تفاصيل الإيجار — مطلوبة فقط عندما ListingType = ForRent أو ForRentAndSale
    // (يتحقق منها CreatePropertyCommandValidator، وليس هذا التعريف).
    DateOnly? RentalStartDate = null,
    DateOnly? RentalEndDate = null,
    RentalDurationType? RentalDurationType = null,

    // مفروش / غير مفروش — اختياري، غير مناسب للأراضي.
    FurnishingStatus? FurnishingStatus = null,

    // Growth engine P8: show only an approximate spot to the public.
    bool HideExactLocation = false,

    // السعر قابل للتفاوض (بيع أو إيجار) — يُعرض في تفاصيل الإعلان فقط.
    bool IsPriceNegotiable = false,

    // The most specific place chosen in the location catalog (any level, governorate down to street). When it is
    // sent, the governorate/district/neighborhood ids and the city text follow from it.
    int? LocationId = null,

    // The branch of the publisher's office the listing is handled from (P4). Optional; must be a current branch of
    // the office the listing is attributed to, which is always the publisher's own (never taken from the request).
    Guid? AgencyBranchId = null
) : IRequest<Guid>;

