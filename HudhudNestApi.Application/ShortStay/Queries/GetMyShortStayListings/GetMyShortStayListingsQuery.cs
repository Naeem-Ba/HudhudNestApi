using MediatR;
using HudhudNestApi.Application.Listings.Views;
using HudhudNestApi.Application.ShortStay.DTOs;
using HudhudNestApi.Application.ShortStay.Interfaces;

namespace HudhudNestApi.Application.ShortStay.Queries.GetMyShortStayListings;

public sealed record GetMyShortStayListingsQuery(Guid OwnerId) : IRequest<IReadOnlyList<ShortStayListingSummaryDto>>;

public sealed class GetMyShortStayListingsQueryHandler
    : IRequestHandler<GetMyShortStayListingsQuery, IReadOnlyList<ShortStayListingSummaryDto>>
{
    private readonly IShortStayListingRepository _listings;
    private readonly IListingViewRepository _views;
    private readonly HudhudNestApi.Application.Common.Interfaces.IImageDeliveryService _images;

    public GetMyShortStayListingsQueryHandler(IShortStayListingRepository listings, IListingViewRepository views, HudhudNestApi.Application.Common.Interfaces.IImageDeliveryService images)
    {
        _listings = listings;
        _views = views;
        _images = images;
    }

    public async Task<IReadOnlyList<ShortStayListingSummaryDto>> Handle(
        GetMyShortStayListingsQuery request, CancellationToken ct)
    {
        var listings = await _listings.GetByOwnerAsync(request.OwnerId, ct);

        var summaries = listings.Select(listing =>
        {
            var cheapestRoomType = listing.RoomTypes.Where(rt => rt.IsActive)
                .OrderBy(rt => rt.BasePricePerNight).FirstOrDefault();

            var (mainPhotoUrl, mainPhotoSrcSet) = HudhudNestApi.Application.ShortStay.Mapping.ShortStayListingMappingExtensions.MainPhoto(listing, _images);

            return new ShortStayListingSummaryDto(
                listing.Id, listing.Title, listing.AccommodationType.Code, listing.AccommodationType.NameAr,
                listing.Capacity, listing.Bedrooms, listing.Bathrooms, cheapestRoomType?.BasePricePerNight,
                listing.CurrencyCode,
                listing.City, listing.Latitude, listing.Longitude, listing.IsPublished,
                mainPhotoUrl, null, 0, listing.IsTakenDown, 0, listing.GovernorateId, mainPhotoSrcSet);
        }).ToList();

        return await _views.WithViewCountsAsync(summaries, ct);
    }
}
