namespace HudhudNestApi.Application.ShortStay.DTOs;

public sealed record BookingDto(
    Guid Id,
    Guid UnitId,
    Guid ShortStayListingId,
    string ListingTitle,
    string CurrencyCode,
    Guid GuestId,
    DateOnly CheckIn,
    DateOnly CheckOut,
    int Adults,
    int Children,
    int Infants,
    string Mode,
    string PaymentMethod,
    decimal TotalAmount,
    decimal DepositAmount,
    decimal RemainingAmount,
    string Status,
    string? HostNote,
    string? CancellationReason,
    DateTime CreatedAt,
    DateTime? RespondedAt,
    DateTime? CancelledAt,
    // When an unconfirmed booking lapses (null once confirmed or finished); the app shows the countdown.
    DateTime? ConfirmationDeadline = null,
    // Set only where the caller is the guest: true once a Completed stay has been reviewed.
    bool? Reviewed = null,
    // Where the booked place is: the listing's own place data, never text cut out of the title. The guest gets the catalog
    // place only when the listing shows its exact place (LocationVisibility = Exact); the host always gets it.
    int? GovernorateId = null,
    int? DistrictId = null,
    int? NeighborhoodId = null,
    string? City = null,
    int? LocationId = null,
    // False once the listing was unpublished, taken down or deleted: the booking page then explains instead of linking to a 404.
    bool ListingIsPublished = true,
    // Host side only: the guest's display name (no phone, no e-mail: contact goes through the booking thread).
    string? GuestName = null,
    // Messages in the booking thread the caller has not read yet.
    int UnreadMessageCount = 0);

public sealed record UnitAvailabilityRangeDto(DateOnly CheckIn, DateOnly CheckOut, string Status);
