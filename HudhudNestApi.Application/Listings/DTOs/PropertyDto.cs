using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using HudhudNestApi.Domain.Enums;

namespace HudhudNestApi.Application.Listings.DTOs;

public sealed class PropertyDto
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;

    // Location
    public string Street { get; set; } = string.Empty;
    public string City { get; set; } = string.Empty;
    public string? Region { get; set; }
    public string CountryCode { get; set; } = string.Empty;
    public string? PostalCode { get; set; }
    public decimal? Latitude { get; set; }
    public decimal? Longitude { get; set; }

    /// <summary>True when Latitude/Longitude are approximate (owner hid the exact spot; Street is then empty).</summary>
    public bool IsLocationApproximate { get; set; }

    /// <summary>The owner's choice; filled only for the owner and admins (management views).</summary>
    public bool? HideExactLocation { get; set; }

    // Structured location (Phase-0 follow-up). BUG FIX: these existed on the
    // Property entity but were never mapped into this DTO, so every response
    // silently dropped them — the property-form edit page could never restore
    // a previously-saved governorate/district/neighborhood/property type.
    public int? GovernorateId { get; set; }
    public int? DistrictId { get; set; }
    public string? DistrictText { get; set; }
    public int? NeighborhoodId { get; set; }
    public string? NeighborhoodText { get; set; }

    /// <summary>The most specific place of the location catalog the listing is placed at (null for listings not yet linked).</summary>
    public int? LocationId { get; set; }
    public int? PropertyTypeId { get; set; }

    // BUG FIX: same issue for the "still available?" staleness feature — the
    // frontend banner reads this field, but it was never in the response.
    public DateTime? LastConfirmedAvailableAt { get; set; }

    // Listing
    public string ListingType { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;

    // Pricing
    public decimal? ColdRent { get; set; }
    public decimal? WarmRent { get; set; }
    public decimal? PurchasePrice { get; set; }
    public decimal? Deposit { get; set; }

    /// <summary>Monthly additional costs (rent only). Saved by the listing form but was never returned, so the detail
    /// page could not show it and the edit form opened with it empty.</summary>
    public decimal? AdditionalCosts { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;

    /// <summary>Owner is open to negotiating the price. Null in list/card payloads — detail and management views only.</summary>
    public bool? IsPriceNegotiable { get; set; }

    // Details
    public int? Rooms { get; set; }
    public decimal? Area { get; set; }
    public string AreaUnit { get; set; } = string.Empty;
    public int? Floor { get; set; }

    // Rental term (Rent only)
    public DateOnly? RentalStartDate { get; set; }
    public DateOnly? RentalEndDate { get; set; }
    public string? RentalDurationType { get; set; }

    /// <summary>The date the property can be moved into. Saved by the listing form; returned for the same reason as
    /// <see cref="AdditionalCosts"/>.</summary>
    public DateTime? AvailableFrom { get; set; }

    // Ownership document type ("OwnershipType" in the UI — see LegalStatusType).
    public string LegalStatus { get; set; } = string.Empty;

    public string FurnishingStatus { get; set; } = string.Empty;

    // Enum name (e.g. "Gas"), like FurnishingStatus. The edit form needs it to show and preserve the stored value.
    public string HeatingType { get; set; } = string.Empty;

    // Features
    public bool HasBalcony { get; set; }
    public bool HasElevator { get; set; }
    public bool HasParkingSpace { get; set; }

    // Ownership
    public Guid OwnerId { get; set; }
    public string OwnerName { get; set; } = string.Empty;

    // BUG FIX (RELEASE-BLOCKERS-AR.md B-5): AgencyId was stamped on Property at creation
    // (CreatePropertyCommandHandler) but never surfaced in this DTO, so an agency's public
    // page had no way to show its own listings. Filter GET /api/properties/search by
    // ?agencyId=... the same way OwnerId already lets a client fetch "this seller's other
    // listings" — see PropertyFilterDto.AgencyId.
    public Guid? AgencyId { get; set; }

    // The office card on the public listing page (offices directory, 2026-11-16). Filled only by the
    // public detail endpoint and only while the office is active; null everywhere else, so the list
    // keeps its database-command budget. The app already rendered these fields, but no endpoint sent them.
    public string? AgencyName { get; set; }
    public string? AgencySlug { get; set; }
    public string? AgencyLogoUrl { get; set; }
    public bool? AgencyIsVerified { get; set; }
    public bool? AgencyIsFoundingOffice { get; set; }
    public double? AgencyRatingAverage { get; set; }
    public int? AgencyRatingCount { get; set; }

    // The office branch the listing is handled from (P4). The id is sent wherever the DTO is; the name and place are
    // filled only by the public detail endpoint, and only while the branch still exists.
    public Guid? AgencyBranchId { get; set; }
    public string? AgencyBranchName { get; set; }
    public string? AgencyBranchAddress { get; set; }

    /// <summary>True when the listing has a verified video. Search lists carry only this flag, never the video itself.</summary>
    public bool HasVideo { get; set; }

    /// <summary>The listing's video (detail page, the owner's edit form). Null in search lists.</summary>
    public HudhudNestApi.Application.Listings.Videos.PropertyVideoDto? Video { get; set; }

    // Publishing
    public bool IsPublished { get; set; }
    public DateTime? PublishedAt { get; set; }

    /// <summary>When the listing was last renewed (extended); null if never. The first publication is not a renewal.</summary>
    public DateTime? RenewedAt { get; set; }

    /// <summary>The date to show users: <see cref="RenewedAt"/> when set, else <see cref="PublishedAt"/>.</summary>
    public DateTime? DisplayDate { get; set; }

    /// <summary>"renewed" or "published": which of the two <see cref="DisplayDate"/> is, for the label.</summary>
    public string DisplayDateKind { get; set; } = "published";

    public DateTime? ExpiresAt { get; set; }

    /// <summary>Counted detail-page views (cooldown-deduplicated). Read-only: only POST /views can raise it.</summary>
    public long ViewCount { get; set; }

    /// <summary>
    /// True while an administrator's take-down is in force. A taken-down listing is never returned by a
    /// public endpoint (it is unpublished); only its owner and administrators can read it, which is how the
    /// owner sees <see cref="TakenDownReason"/> in "My listings" (QA Phase 8, P8-D10).
    /// </summary>
    public bool IsTakenDown { get; set; }
    public string? TakenDownReason { get; set; }

    // Paid featured placement. IsFeatured is the EFFECTIVE value at response time, not the
    // raw column: the sweep that clears a lapsed flag runs every six hours, so between sweeps
    // the row can still say true for a window that has already expired. FeaturedUntil is the
    // raw value — it is the record of what was paid for and when it runs out.
    public bool IsFeatured { get; set; }
    public DateTime? FeaturedUntil { get; set; }

    /// <summary>
    /// True on a featured listing whose governorate is one the caller asked to be favoured
    /// (the <c>interestGovernorateIds</c> list parameter). Drives the "in your area" badge.
    /// Always false when the parameter is absent and on every non-list payload.
    /// </summary>
    public bool MatchesInterestArea { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Related
    /// <summary>Watermarked delivery URL (800 px) of the main photo, or the legacy public URL until the photo is migrated.</summary>
    public string? MainImageUrl { get; set; }
    /// <summary>Signed <c>srcset</c> (480/800/1280/1920) of the main photo; null for a legacy photo.</summary>
    public string? MainImageSrcSet { get; set; }
    /// <summary>Watermarked delivery URLs (1280 px) in display order.</summary>
    public List<string> ImageUrls { get; set; } = new();
    /// <summary>Signed <c>srcset</c> per photo, parallel to <see cref="ImageUrls"/>; filled on detail and management views only.</summary>
    public List<string?> ImageSrcSets { get; set; } = new();
    public List<AmenityDto> Amenities { get; set; } = new();
}

public sealed class AmenityDto
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Category { get; set; }
    public string? IconName { get; set; }
}

