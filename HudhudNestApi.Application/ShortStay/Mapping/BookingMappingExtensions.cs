using HudhudNestApi.Application.ShortStay.DTOs;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Domain.ShortStay.Enums;

namespace HudhudNestApi.Application.ShortStay.Mapping;

public static class BookingMappingExtensions
{
    /// <summary>
    /// The booking as <paramref name="viewerId"/> may see it. The listing's place (the one address the platform keeps for it:
    /// governorate / district / neighbourhood / city, and the catalog place) goes to the host in full; to the guest it follows the
    /// listing's own visibility rule, so an Approximate listing does not give its exact catalog place away through a booking.
    /// </summary>
    public static BookingDto ToDto(this Booking booking, ShortStayListing listing, Guid viewerId)
    {
        var isHost = viewerId == listing.OwnerId;
        var exactPlaceAllowed = isHost || listing.LocationVisibility == LocationVisibility.Exact;

        return booking.ToDto(listing.Id, listing.Title, listing.CurrencyCode) with
        {
            GovernorateId = listing.GovernorateId,
            DistrictId = listing.DistrictId,
            NeighborhoodId = listing.NeighborhoodId,
            City = listing.City,
            LocationId = exactPlaceAllowed ? listing.LocationId : null,
            ListingIsPublished = listing.IsPublished && !listing.IsDeleted && !listing.IsTakenDown,
        };
    }

    public static BookingDto ToDto(this Booking booking, Guid shortStayListingId, string listingTitle, string currencyCode) => new(
        Id: booking.Id,
        UnitId: booking.UnitId,
        ShortStayListingId: shortStayListingId,
        ListingTitle: listingTitle,
        CurrencyCode: currencyCode,
        GuestId: booking.GuestId,
        CheckIn: booking.CheckIn,
        CheckOut: booking.CheckOut,
        Adults: booking.Guests.Adults,
        Children: booking.Guests.Children,
        Infants: booking.Guests.Infants,
        Mode: booking.Mode.ToString(),
        PaymentMethod: booking.PaymentMethod.ToString(),
        TotalAmount: booking.TotalAmount,
        DepositAmount: booking.DepositAmount,
        RemainingAmount: booking.RemainingAmount,
        Status: booking.Status.ToString(),
        HostNote: booking.HostNote,
        CancellationReason: booking.CancellationReason,
        CreatedAt: booking.CreatedAt,
        RespondedAt: booking.RespondedAt,
        CancelledAt: booking.CancelledAt,
        ConfirmationDeadline: booking.ConfirmationDeadline);
}
