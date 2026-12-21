using MediatR;
using HudhudNestApi.Application.Favorites.DTOs;
using HudhudNestApi.Application.Common.Images;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Favorites.Interfaces;
using HudhudNestApi.Domain.Listings.Enums;

namespace HudhudNestApi.Application.Favorites.Queries.GetMyFavorites;

public sealed class GetMyFavoritesQueryHandler
    : IRequestHandler<GetMyFavoritesQuery, IReadOnlyList<FavoriteDto>>
{
    private readonly IFavoriteRepository _favorites;
    private readonly IImageDeliveryService? _images;

    public GetMyFavoritesQueryHandler(IFavoriteRepository favorites, IImageDeliveryService? images = null)
    {
        _favorites = favorites;
        _images = images;
    }

    /// <summary>
    /// One list for every kind of listing: sale/rent listings and short stays, newest saved first, each entry
    /// tagged with its <see cref="ListingKind"/> so the client never has to guess which table an id belongs to.
    /// </summary>
    public async Task<IReadOnlyList<FavoriteDto>> Handle(
        GetMyFavoritesQuery request,
        CancellationToken cancellationToken)
    {
        var properties = await _favorites.GetByUserIdAsync(request.UserId, cancellationToken);
        var stays = await _favorites.GetShortStayByUserIdAsync(request.UserId, cancellationToken);
        if (stays.Count == 0)
            return properties;

        var shortStays = stays.Select(stay => new FavoriteDto(
            stay.ListingId,
            stay.CreatedAt,
            new FavoritePropertyDto(
                stay.Title,
                stay.City ?? string.Empty,
                string.Empty,
                ColdRent: null,
                PurchasePrice: null,
                MainImageUrl: _images is null
                    ? stay.PhotoUrl
                    : _images.GetUrl(stay.PhotoUrl, stay.PhotoPublicId, ImageDeliveryDefaults.CardWidth),
                WarmRent: null,
                CurrencyCode: stay.CurrencyCode,
                PricePerNight: stay.FromPricePerNight,
                Capacity: stay.Capacity,
                Bedrooms: stay.Bedrooms),
            ListingKind.ShortStay));

        return properties.Concat(shortStays).OrderByDescending(favorite => favorite.CreatedAt).ToList();
    }
}

