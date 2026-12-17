using MediatR;
using HudhudNestApi.Application.Listings.Views;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Application.ShortStay.DTOs;
using HudhudNestApi.Application.ShortStay.Interfaces;

namespace HudhudNestApi.Application.ShortStay.Queries.SearchShortStayListings;

public sealed record SearchShortStayListingsQuery(ShortStayListingSearchFilter Filter)
    : IRequest<PagedResult<ShortStayListingSummaryDto>>;

public sealed class SearchShortStayListingsQueryHandler
    : IRequestHandler<SearchShortStayListingsQuery, PagedResult<ShortStayListingSummaryDto>>
{
    private readonly IShortStayListingRepository _listings;
    private readonly IListingViewRepository _views;
    private readonly IShortStayReviewRepository _reviews;
    private readonly HudhudNestApi.Application.Common.Interfaces.IImageDeliveryService _images;

    public SearchShortStayListingsQueryHandler(
        IShortStayListingRepository listings, IListingViewRepository views, IShortStayReviewRepository reviews,
        HudhudNestApi.Application.Common.Interfaces.IImageDeliveryService images)
    {
        _images = images;
        _listings = listings;
        _views = views;
        _reviews = reviews;
    }

    public async Task<PagedResult<ShortStayListingSummaryDto>> Handle(
        SearchShortStayListingsQuery request, CancellationToken ct)
    {
        var page = await _listings.SearchAsync(request.Filter, ct);

        // S07: the cards used to show no rating at all. One grouped read for the page.
        var ratings = await _reviews.GetRatingSummariesAsync(page.Items.Select(l => l.Id).ToList(), ct);

        var items = page.Items.Select(listing =>
        {
            var cheapestRoomType = listing.RoomTypes
                .Where(rt => rt.IsActive)
                .OrderBy(rt => rt.BasePricePerNight)
                .FirstOrDefault();

            var (mainPhotoUrl, mainPhotoSrcSet) = HudhudNestApi.Application.ShortStay.Mapping.ShortStayListingMappingExtensions.MainPhoto(listing, _images);

            return new ShortStayListingSummaryDto(
                Id: listing.Id,
                Title: listing.Title,
                AccommodationTypeCode: listing.AccommodationType.Code,
                AccommodationTypeNameAr: listing.AccommodationType.NameAr,
                Capacity: listing.Capacity,
                Bedrooms: listing.Bedrooms,
                Bathrooms: listing.Bathrooms,
                FromPricePerNight: cheapestRoomType?.BasePricePerNight,
                CurrencyCode: listing.CurrencyCode,
                City: listing.City,
                Latitude: listing.LocationVisibility == Domain.ShortStay.Enums.LocationVisibility.Exact
                    ? listing.Latitude
                    : Domain.ShortStay.Entities.ShortStayListing.ApproximateCoordinate(listing.Latitude),
                Longitude: listing.LocationVisibility == Domain.ShortStay.Enums.LocationVisibility.Exact
                    ? listing.Longitude
                    : Domain.ShortStay.Entities.ShortStayListing.ApproximateCoordinate(listing.Longitude),
                IsPublished: listing.IsPublished,
                MainPhotoUrl: mainPhotoUrl,
                MainPhotoSrcSet: mainPhotoSrcSet,
                AverageRating: ratings.TryGetValue(listing.Id, out var rating) ? Math.Round(rating.Average, 1) : null,
                ReviewCount: ratings.TryGetValue(listing.Id, out var summary) ? summary.Count : 0,
                GovernorateId: listing.GovernorateId);
        }).ToList();

        return new PagedResult<ShortStayListingSummaryDto>
        {
            Items = (await _views.WithViewCountsAsync(items, ct)).ToList(),
            TotalCount = page.TotalCount,
            Page = page.Page,
            PageSize = page.PageSize,
        };
    }
}
