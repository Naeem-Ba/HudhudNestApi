using HudhudNestApi.Application.Favorites.DTOs;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.ShortStay.Entities;

namespace HudhudNestApi.Application.Favorites.Interfaces;

public interface IFavoriteRepository
{
    Task<IReadOnlyList<FavoriteDto>> GetByUserIdAsync(Guid userId, CancellationToken ct = default);
    Task<bool> ExistsAsync(Guid userId, Guid propertyId, CancellationToken ct = default);
    /// <summary>
    /// True when the listing exists and the user may see it: it is published, or the user owns it.
    /// A draft of someone else must look as missing (QA Phase 12, P12-D04).
    /// </summary>
    Task<bool> PropertyVisibleToAsync(Guid propertyId, Guid userId, CancellationToken ct = default);
    Task<Favorite?> GetAsync(Guid userId, Guid propertyId, CancellationToken ct = default);
    void Add(Favorite favorite);
    void Remove(Favorite favorite);

    // Short stays: their own table and their own ids, so the same operations exist beside the property ones.

    /// <summary>The user's saved short stays that a visitor can still open (published, or the user's own), newest first.</summary>
    Task<IReadOnlyList<ShortStayFavoriteRow>> GetShortStayByUserIdAsync(Guid userId, CancellationToken ct = default);
    /// <summary>True when the short stay exists and the user may see it: it is published, or the user owns it.</summary>
    Task<bool> ShortStayVisibleToAsync(Guid listingId, Guid userId, CancellationToken ct = default);
    Task<bool> ShortStayExistsAsync(Guid userId, Guid listingId, CancellationToken ct = default);
    Task<ShortStayFavorite?> GetShortStayAsync(Guid userId, Guid listingId, CancellationToken ct = default);
    void AddShortStay(ShortStayFavorite favorite);
    void RemoveShortStay(ShortStayFavorite favorite);
}

/// <summary>A saved short stay as read from the database; the photo is turned into a delivery URL by the query handler.</summary>
public sealed record ShortStayFavoriteRow(
    Guid ListingId,
    DateTime CreatedAt,
    string Title,
    string? City,
    string CurrencyCode,
    decimal? FromPricePerNight,
    int Capacity,
    int Bedrooms,
    string? PhotoUrl,
    string? PhotoPublicId);

