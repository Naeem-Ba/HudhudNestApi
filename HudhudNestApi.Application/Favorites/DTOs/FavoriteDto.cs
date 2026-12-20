using HudhudNestApi.Domain.Listings.Enums;

namespace HudhudNestApi.Application.Favorites.DTOs;

/// <summary>
/// One saved listing. <see cref="PropertyId"/> is the listing's id in the table <see cref="ListingKind"/> names
/// (the field predates short stays and keeps its name so existing clients keep working): always read the two together.
/// </summary>
public sealed record FavoriteDto(
    Guid PropertyId,
    DateTime CreatedAt,
    FavoritePropertyDto Property,
    ListingKind ListingKind = ListingKind.Property);

public sealed record FavoritePropertyDto(
    string Title,
    string City,
    string CountryCode,
    decimal? ColdRent,
    decimal? PurchasePrice,
    string? MainImageUrl,
    decimal? WarmRent,
    string CurrencyCode,
    /// <summary>Short stays only: the lowest nightly price ("from"), in <see cref="CurrencyCode"/>.</summary>
    decimal? PricePerNight = null,
    int? Capacity = null,
    int? Bedrooms = null);

