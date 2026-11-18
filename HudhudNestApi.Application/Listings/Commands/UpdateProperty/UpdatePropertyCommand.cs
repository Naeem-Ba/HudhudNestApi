using MediatR;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Enums;

namespace HudhudNestApi.Application.Listings.Commands.UpdateProperty;

/// <summary>
/// Partial-update command. All fields are nullable — only non-null values are applied.
/// This avoids the anti-pattern of accidentally overwriting fields with null.
///
/// BUG FIX: Was an empty "internal class UpdatePropertyCommand {}" — completely missing.
/// </summary>
public sealed record UpdatePropertyCommand(
    Guid PropertyId,
    Guid RequestingUserId,         // Authorization: must be owner (or admin)

    // Core
    string? Title,
    string? Description,

    // Address
    string? Street,
    string? City,
    string? Region,
    string? CountryCode,
    string? PostalCode,

    // Structured location (tech-debt cleanup — see Phase-0 notes)
    int? GovernorateId,
    int? DistrictId,
    string? DistrictText,
    int? NeighborhoodId,
    string? NeighborhoodText,
    int? PropertyTypeId,

    // Geo
    decimal? Latitude,
    decimal? Longitude,

    // Pricing
    decimal? ColdRent,
    decimal? WarmRent,
    decimal? PurchasePrice,
    decimal? Deposit,
    decimal? AdditionalCosts,
    string? CurrencyCode,

    // Physical
    int? Rooms,
    decimal? Area,
    AreaUnit? AreaUnit,
    int? Floor,
    int? TotalFloors,

    // Rental term (Rent only — see Property.RentalStartDate's doc comment)
    DateOnly? RentalStartDate,
    DateOnly? RentalEndDate,
    RentalDurationType? RentalDurationType,

    // Ownership document type ("OwnershipType" in the UI) + furnishing
    LegalStatusType? LegalStatus,
    FurnishingStatus? FurnishingStatus,

    // Features
    bool? HasBalcony,
    bool? HasElevator,
    bool? HasParkingSpace,
    HeatingType? HeatingType,

    // Classification
    PropertyStatus? Status,
    PropertyCondition? Condition,
    EnergyEfficiencyType? EnergyEfficiency,

    // Dates
    DateTime? AvailableFrom,
    DateTime? ExpiresAt,           // Ignored by the handler — see UpdatePropertyCommandHandler (F-01)

    // Publishing — triggers domain methods Publish()/Unpublish()
    bool? IsPublished,

    // Amenities (the "المرافق" checkboxes). null = leave the stored set alone; a list (even an empty
    // one) replaces it. The create path accepted these but the edit path silently dropped them, so
    // amenities picked while editing were never saved.
    List<Guid>? AmenityIds = null,

    // Growth engine P8: null = keep the stored choice.
    bool? HideExactLocation = null,

    // null = keep the stored choice.
    bool? IsPriceNegotiable = null,

    // null = keep the stored place; otherwise the most specific catalog place chosen (see CreatePropertyCommand).
    int? LocationId = null,

    // Optional fields to empty, by name (see ClearableFields). null alone means "keep", so an owner who
    // entered additional costs or an availability date had no way to remove them again.
    List<string>? ClearFields = null
) : IRequest<bool>
{
    /// <summary>
    /// An edit that changes nothing but the status, so every status change, whichever endpoint it came
    /// through, runs the same rules (Expired is system-only, listing-type fit, quota on reopening,
    /// distribution event, notifications).
    /// </summary>
    public static UpdatePropertyCommand StatusOnly(Guid propertyId, Guid requestingUserId, PropertyStatus status)
        => new(
            PropertyId: propertyId,
            RequestingUserId: requestingUserId,
            Title: null,
            Description: null,
            Street: null,
            City: null,
            Region: null,
            CountryCode: null,
            PostalCode: null,
            GovernorateId: null,
            DistrictId: null,
            DistrictText: null,
            NeighborhoodId: null,
            NeighborhoodText: null,
            PropertyTypeId: null,
            Latitude: null,
            Longitude: null,
            ColdRent: null,
            WarmRent: null,
            PurchasePrice: null,
            Deposit: null,
            AdditionalCosts: null,
            CurrencyCode: null,
            Rooms: null,
            Area: null,
            AreaUnit: null,
            Floor: null,
            TotalFloors: null,
            RentalStartDate: null,
            RentalEndDate: null,
            RentalDurationType: null,
            LegalStatus: null,
            FurnishingStatus: null,
            HasBalcony: null,
            HasElevator: null,
            HasParkingSpace: null,
            HeatingType: null,
            Status: status,
            Condition: null,
            EnergyEfficiency: null,
            AvailableFrom: null,
            ExpiresAt: null,
            IsPublished: null);

    /// <summary>The fields an edit may empty: nullable on the listing and never required by a listing type.</summary>
    public static readonly IReadOnlySet<string> ClearableFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        nameof(Deposit),
        nameof(AdditionalCosts),
        nameof(Floor),
        nameof(TotalFloors),
        nameof(AvailableFrom),
        nameof(RentalStartDate),
        nameof(RentalEndDate),
        nameof(RentalDurationType)
    };

    /// <summary>True when <paramref name="field"/> is listed in <see cref="ClearFields"/>.</summary>
    public bool Clears(string field) =>
        ClearFields is not null && ClearFields.Contains(field, StringComparer.OrdinalIgnoreCase);
}

