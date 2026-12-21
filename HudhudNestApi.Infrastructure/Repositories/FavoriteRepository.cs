using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Favorites.DTOs;
using HudhudNestApi.Application.Favorites.Interfaces;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Repositories;

public sealed class FavoriteRepository : IFavoriteRepository
{
    private readonly AppDbContext _db;

    public FavoriteRepository(AppDbContext db)
        => _db = db;

    public async Task<IReadOnlyList<FavoriteDto>> GetByUserIdAsync(
        Guid userId,
        CancellationToken ct = default)
    {
        return await _db.Favorites
            .AsNoTracking()
            .Where(favorite => favorite.UserId == userId)
            // A listing unpublished after it was saved must not keep showing its title, price and photo.
            .Where(favorite => favorite.Property!.IsPublished || favorite.Property.OwnerId == userId)
            .Include(favorite => favorite.Property)
                .ThenInclude(property => property!.Images.Where(image => image.IsMain))
            .Select(favorite => new FavoriteDto(
                favorite.PropertyId,
                favorite.CreatedAt,
                new FavoritePropertyDto(
                    favorite.Property!.Title,
                    favorite.Property.City,
                    favorite.Property.CountryCode,
                    favorite.Property.ColdRent,
                    favorite.Property.PurchasePrice,
                    favorite.Property.Images
                        .Where(image => image.IsMain)
                        .Select(image => image.Url)
                        .FirstOrDefault(),
                    favorite.Property.WarmRent,
                    favorite.Property.CurrencyCode)))
            .ToListAsync(ct);
    }

    public Task<bool> ExistsAsync(Guid userId, Guid propertyId, CancellationToken ct = default)
    {
        return _db.Favorites
            .AnyAsync(favorite => favorite.UserId == userId && favorite.PropertyId == propertyId, ct);
    }

    public Task<bool> PropertyVisibleToAsync(Guid propertyId, Guid userId, CancellationToken ct = default)
    {
        return _db.Properties.AnyAsync(
            property => property.Id == propertyId && (property.IsPublished || property.OwnerId == userId), ct);
    }

    public Task<Favorite?> GetAsync(Guid userId, Guid propertyId, CancellationToken ct = default)
    {
        return _db.Favorites
            .FirstOrDefaultAsync(favorite => favorite.UserId == userId && favorite.PropertyId == propertyId, ct);
    }

    public void Add(Favorite favorite)
    {
        _db.Favorites.Add(favorite);
    }

    public void Remove(Favorite favorite)
    {
        _db.Favorites.Remove(favorite);
    }

    public async Task<IReadOnlyList<ShortStayFavoriteRow>> GetShortStayByUserIdAsync(Guid userId, CancellationToken ct = default)
    {
        // The listing's own query filter hides deleted listings; a take-down or unpublish hides it here exactly as it hides a
        // property. The row stays, so a listing that is published again is back in the list (nothing is lost).
        return await _db.ShortStayFavorites
            .AsNoTracking()
            .Where(favorite => favorite.UserId == userId)
            .Where(favorite => favorite.ShortStayListing.IsPublished || favorite.ShortStayListing.OwnerId == userId)
            .OrderByDescending(favorite => favorite.CreatedAt)
            .Select(favorite => new ShortStayFavoriteRow(
                favorite.ShortStayListingId,
                favorite.CreatedAt,
                favorite.ShortStayListing.Title,
                favorite.ShortStayListing.City,
                favorite.ShortStayListing.CurrencyCode,
                favorite.ShortStayListing.RoomTypes
                    .Where(roomType => roomType.IsActive)
                    .Select(roomType => (decimal?)roomType.BasePricePerNight)
                    .Min(),
                favorite.ShortStayListing.Capacity,
                favorite.ShortStayListing.Bedrooms,
                favorite.ShortStayListing.Photos.OrderBy(photo => photo.SortOrder).Select(photo => photo.Url).FirstOrDefault(),
                favorite.ShortStayListing.Photos.OrderBy(photo => photo.SortOrder).Select(photo => photo.PublicId).FirstOrDefault()))
            .ToListAsync(ct);
    }

    public Task<bool> ShortStayVisibleToAsync(Guid listingId, Guid userId, CancellationToken ct = default)
    {
        return _db.ShortStayListings.AnyAsync(
            listing => listing.Id == listingId && (listing.IsPublished || listing.OwnerId == userId), ct);
    }

    public Task<bool> ShortStayExistsAsync(Guid userId, Guid listingId, CancellationToken ct = default)
    {
        return _db.ShortStayFavorites
            .AnyAsync(favorite => favorite.UserId == userId && favorite.ShortStayListingId == listingId, ct);
    }

    public Task<ShortStayFavorite?> GetShortStayAsync(Guid userId, Guid listingId, CancellationToken ct = default)
    {
        return _db.ShortStayFavorites
            .FirstOrDefaultAsync(favorite => favorite.UserId == userId && favorite.ShortStayListingId == listingId, ct);
    }

    public void AddShortStay(ShortStayFavorite favorite)
    {
        _db.ShortStayFavorites.Add(favorite);
    }

    public void RemoveShortStay(ShortStayFavorite favorite)
    {
        _db.ShortStayFavorites.Remove(favorite);
    }
}
