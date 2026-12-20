using MediatR;
using HudhudNestApi.Application.Favorites.DTOs;
using HudhudNestApi.Domain.Listings.Enums;

namespace HudhudNestApi.Application.Favorites.Commands.AddFavorite;

/// <summary>
/// <see cref="PropertyId"/> is the id of the listing in the table <see cref="ListingKind"/> names (the name predates
/// short stays). The kind defaults to a sale/rent listing, so existing callers are unchanged.
/// </summary>
public sealed record AddFavoriteCommand(
    Guid UserId,
    Guid PropertyId,
    ListingKind ListingKind = ListingKind.Property) : IRequest<FavoriteMutationResult>;

