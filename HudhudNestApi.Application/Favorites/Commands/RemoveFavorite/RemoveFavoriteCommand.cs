using MediatR;
using HudhudNestApi.Application.Favorites.DTOs;
using HudhudNestApi.Domain.Listings.Enums;

namespace HudhudNestApi.Application.Favorites.Commands.RemoveFavorite;

public sealed record RemoveFavoriteCommand(
    Guid UserId,
    Guid PropertyId,
    ListingKind ListingKind = ListingKind.Property) : IRequest<FavoriteMutationResult>;

