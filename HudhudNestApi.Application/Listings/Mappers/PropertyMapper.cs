using HudhudNestApi.Domain.Listings;
// Property -> PropertyDto mapping.
//
// WHY IT LIVES HERE: it started life as an internal static method on a query handler, which
// other handlers then reached into — coupling handlers to each other, and letting a second
// copy drift out of sync with this one for months. A dedicated mapper is the correct pattern,
// and having exactly one is the point.
//
// USAGE:
//   using HudhudNestApi.Application.Listings.Mappers;
//   var dto = PropertyMapper.ToDto(property);            // clock = DateTime.UtcNow
//   var dto = PropertyMapper.ToDto(property, asOfUtc);   // fixed clock, for tests and pages


using HudhudNestApi.Application.Common.Images;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.DTOs;
using HudhudNestApi.Domain.Listings.Entities;

namespace HudhudNestApi.Application.Listings.Mappers;

public static class PropertyMapper
{
    /// <summary>
    /// The single Property -> PropertyDto mapping. There used to be a second one
    /// (GetPropertyByIdQueryHandler.MapToDto) serving the public detail and list endpoints,
    /// and it silently fell seven fields behind this one — the structured-location fix landed
    /// here and never there. It has been deleted; every caller goes through this method now.
    ///
    /// asOfUtc is injectable so the featured window can be evaluated at a fixed instant in
    /// tests, and so a whole page of results is mapped against one clock reading.
    /// </summary>
    /// <param name="revealExactLocation">True only for the owner's and admins' management views. It also decides the
    /// owner's name: management views carry the full name, every public view the public name (S-10).</param>
    /// <param name="images">The photo delivery service. Production callers always pass it: it turns the stored photo references
    /// into watermarked, signed delivery URLs. Null leaves the stored URLs as they are (unit tests, legacy photos only).</param>
    public static PropertyDto ToDto(Property p, DateTime? asOfUtc = null, bool revealExactLocation = false, bool includeVideo = false, IImageDeliveryService? images = null)
    {
        var dto = Map(p, asOfUtc);
        ApplyImageDelivery(dto, p, images, withSrcSets: includeVideo);
        if (!includeVideo)
            dto.Video = null;
        if (revealExactLocation)
        {
            dto.HideExactLocation = p.HideExactLocation;
        }
        else
        {
            // S-10: the PUBLIC name only (display name, else first name + initial), never the full legal name.
            dto.OwnerName = p.Owner is not null ? p.Owner.GetPublicName() : string.Empty;
        }

        if (!revealExactLocation && p.HidesExactLocationFromPublic)
        {
            dto.Latitude = LocationPrivacy.Approximate(p.Latitude);
            dto.Longitude = LocationPrivacy.Approximate(p.Longitude);
            dto.Street = string.Empty;
            dto.IsLocationApproximate = true;
        }

        return dto;
    }

    private static HudhudNestApi.Domain.Listings.Entities.PropertyVideo? ReadyVideo(Property p)
        => p.Videos.FirstOrDefault(v => v.Status == HudhudNestApi.Domain.Listings.Enums.PropertyVideoStatus.Ready);

    private static PropertyDto Map(Property p, DateTime? asOfUtc) => new()
    {
        Id = p.Id,
        Title = p.Title,
        Description = p.Description,

        // Location
        Street = p.Street,
        City = p.City,
        Region = p.Region,
        CountryCode = p.CountryCode,
        PostalCode = p.PostalCode,
        Latitude = p.Latitude,
        Longitude = p.Longitude,

        // Structured location + freshness — see PropertyDto's doc comments
        // for why these were missing before this pass.
        GovernorateId = p.GovernorateId,
        DistrictId = p.DistrictId,
        DistrictText = p.DistrictText,
        NeighborhoodId = p.NeighborhoodId,
        NeighborhoodText = p.NeighborhoodText,
        LocationId = p.LocationId,
        PropertyTypeId = p.PropertyTypeId,
        LastConfirmedAvailableAt = p.LastConfirmedAvailableAt,

        // Listing
        ListingType = p.ListingType.ToString(),
        Status = p.Status.ToString(),

        // Pricing
        ColdRent = p.ColdRent,
        WarmRent = p.WarmRent,
        PurchasePrice = p.PurchasePrice,
        Deposit = p.Deposit,
        AdditionalCosts = p.AdditionalCosts,
        IsPriceNegotiable = p.IsPriceNegotiable,
        CurrencyCode = p.CurrencyCode,

        // Details
        Rooms = p.Rooms,
        Area = p.Area,
        AreaUnit = p.AreaUnit.ToString(),
        Floor = p.Floor,

        // Rental term (Rent only) + ownership/furnishing — see Property's
        // doc comments for why these live directly on the entity.
        RentalStartDate = p.RentalStartDate,
        RentalEndDate = p.RentalEndDate,
        RentalDurationType = p.RentalDurationType?.ToString(),
        AvailableFrom = p.AvailableFrom,
        LegalStatus = p.LegalStatus.ToString(),
        FurnishingStatus = p.FurnishingStatus.ToString(),
        HeatingType = p.HeatingType.ToString(),

        // Features
        HasBalcony = p.HasBalcony,
        HasElevator = p.HasElevator,
        HasParkingSpace = p.HasParkingSpace,

        // Ownership
        OwnerId = p.OwnerId,
        OwnerName = p.Owner is not null
            ? $"{p.Owner.FirstName} {p.Owner.LastName}".Trim()
            : string.Empty,

        // See PropertyDto.AgencyId's doc comment (RELEASE-BLOCKERS-AR.md B-5).
        AgencyId = p.AgencyId,
        AgencyBranchId = p.AgencyBranchId,

        // Publishing
        IsPublished = p.IsPublished,
        PublishedAt = p.PublishedAt,
        RenewedAt = p.RenewedAt,
        DisplayDate = p.DisplayDate,
        DisplayDateKind = p.DisplayDateKind,
        ExpiresAt = p.ExpiresAt,
        IsTakenDown = p.IsTakenDown,
        TakenDownReason = p.TakenDownReason,

        // Paid featured placement — effective value, not the raw flag. See PropertyDto.
        IsFeatured = p.IsCurrentlyFeatured(asOfUtc ?? DateTime.UtcNow),
        FeaturedUntil = p.FeaturedUntil,

        // Timestamps
        CreatedAt = p.CreatedAt,
        UpdatedAt = p.UpdatedAt,

        // Video: the flag always, the file reference only where the page will play it (never in search lists).
        HasVideo = ReadyVideo(p) is not null,
        Video = ReadyVideo(p) is { Url: not null } video
            ? new HudhudNestApi.Application.Listings.Videos.PropertyVideoDto(video.Url, video.PosterUrl, video.DurationSeconds, video.SizeBytes)
            : null,

        // Images
        MainImageUrl = p.Images.FirstOrDefault(i => i.IsMain)?.Url,
        ImageUrls = p.Images
            .OrderBy(i => i.SortOrder)
            .Select(i => i.Url)
            .ToList(),

        // Amenities
        Amenities = p.PropertyAmenities
            .Select(pa => new AmenityDto
            {
                Id = pa.AmenityId,
                Name = pa.Amenity?.Name ?? string.Empty,
                Category = pa.Amenity?.Category,
                IconName = pa.Amenity?.IconName
            })
            .ToList()
    };

    /// <summary>
    /// Replaces the stored photo references with delivery URLs. Main photo at card size, every photo at page size;
    /// srcsets only where a page needs them (details and management), so list payloads stay small.
    /// </summary>
    internal static void ApplyImageDelivery(PropertyDto dto, Property p, IImageDeliveryService? images, bool withSrcSets)
    {
        if (images is null) return;

        var ordered = p.Images.OrderBy(i => i.SortOrder).ToList();
        var main = p.Images.FirstOrDefault(i => i.IsMain);

        dto.MainImageUrl = main is null ? null : images.GetUrl(main.Url, main.PublicId, ImageDeliveryDefaults.CardWidth);
        dto.MainImageSrcSet = main is null ? null : images.GetSrcSet(main.Url, main.PublicId);
        dto.ImageUrls = ordered
            .Select(i => images.GetUrl(i.Url, i.PublicId, ImageDeliveryDefaults.DefaultWidth))
            .Where(u => !string.IsNullOrWhiteSpace(u))
            .Select(u => u!)
            .ToList();
        dto.ImageSrcSets = withSrcSets
            ? ordered.Where(i => !string.IsNullOrWhiteSpace(images.GetUrl(i.Url, i.PublicId, ImageDeliveryDefaults.DefaultWidth)))
                     .Select(i => images.GetSrcSet(i.Url, i.PublicId)).ToList()
            : new List<string?>();
    }
}

