using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Agencies.Enums;

namespace HudhudNestApi.Application.Agencies.Directory;

/// <summary>Kind of deal an office must have at least one live listing of, for the directory filter.</summary>
public enum AgencyDirectoryDeal
{
    /// <summary>A property for sale (ForSale, or ForRentAndSale).</summary>
    Sale = 1,

    /// <summary>A property for long-term rent (ForRent, or ForRentAndSale).</summary>
    Rent = 2,

    /// <summary>A published short-stay listing attributed to the office.</summary>
    ShortStay = 3,

    /// <summary>A published investment project built on one of the office's properties.</summary>
    Investment = 4,
}

/// <summary>
/// Directory order. Deliberately has no "verified first" or "featured first" option: verification is a
/// filter and a badge, never a ranking signal, and paid placement is a later, separate feature.
/// </summary>
public enum AgencyDirectorySort
{
    MostListings = 0,
    TopRated = 1,
    Newest = 2,

    /// <summary>Nearest branch first. Needs a point (latitude and longitude); the default when one is given.</summary>
    Nearest = 3,
}

public sealed record AgencyDirectoryFilter(
    string? Search = null,
    int? GovernorateId = null,
    int? DistrictId = null,
    int? NeighborhoodId = null,
    int? PropertyTypeId = null,
    AgencyDirectoryDeal? Deal = null,
    bool VerifiedOnly = false,
    double? MinRating = null,
    AgencyDirectorySort Sort = AgencyDirectorySort.MostListings,
    int Page = 1,
    int PageSize = 20,
    double? Latitude = null,
    double? Longitude = null,
    double? RadiusKm = null)
{
    /// <summary>"Near me": only offices with a branch within <see cref="RadiusKm"/> of the point.</summary>
    public bool IsNearby => Latitude.HasValue && Longitude.HasValue;
}

/// <summary>
/// An office's live listings split by kind. "Live" has ONE definition, written once in
/// <c>OfficeListingRules</c> (Infrastructure): on-market properties, published short stays and published
/// investment projects the office offers. Every listing is counted once, in exactly one bucket, so
/// <see cref="Total"/> is the sum of the buckets; a property listed for both sale and rent is
/// <see cref="SaleAndRent"/>, not counted twice. Clients show "for sale" as <c>Sale + SaleAndRent</c> and
/// "for rent" as <c>Rent + SaleAndRent</c>.
/// </summary>
public sealed record OfficeListingCountsDto(
    int Sale,
    int Rent,
    int SaleAndRent,
    int ShortStay,
    int Investment)
{
    public int Total => Sale + Rent + SaleAndRent + ShortStay + Investment;
}

/// <summary>One office card in the public directory. Only data the public office page already shows.</summary>
public sealed record AgencyDirectoryItemDto(
    Guid Id,
    string Name,
    string Slug,
    string? LogoUrl,
    string? Description,
    string? ContactPhone,
    string? ContactEmail,
    string? City,
    int? GovernorateId,
    int? DistrictId,
    int? NeighborhoodId,
    AgencyVerificationStatus VerificationStatus,
    int ActiveListingCount,
    double RatingAverage,
    int RatingCount,
    DateTime CreatedAt,

    /// <summary>Near me only: distance in metres to the office's nearest branch, and that branch's name.</summary>
    double? DistanceMeters = null,
    string? NearestBranchName = null,

    /// <summary>The same live listings as <see cref="ActiveListingCount"/>, split by kind.</summary>
    OfficeListingCountsDto? ListingCounts = null,

    /// <summary>The office holds the Founding Office badge. A plain flag: no date, no reason, no administrator.</summary>
    bool IsFoundingOffice = false);

/// <summary>A branch as shown on the office page and in the owner's branch list.</summary>
public sealed record AgencyBranchDto(
    Guid Id,
    string Name,
    bool IsMain,
    int GovernorateId,
    int? DistrictId,
    int? NeighborhoodId,
    string? Address,
    string? ContactPhone,
    decimal? Latitude,
    decimal? Longitude);

/// <summary>One branch on the offices map (only branches with coordinates, of listed offices).</summary>
public sealed record AgencyMapMarkerDto(
    Guid AgencyId,
    string Slug,
    string Name,
    string? LogoUrl,
    bool IsVerified,
    Guid BranchId,
    string BranchName,
    bool IsMain,
    decimal Latitude,
    decimal Longitude);

/// <summary>Markers inside the asked box; <see cref="IsTruncated"/> when there were more than the cap.</summary>
public sealed record AgencyMapResultDto(IReadOnlyList<AgencyMapMarkerDto> Markers, bool IsTruncated);

/// <summary>How many listed offices sit in each place, so the client only offers places with results.</summary>
public sealed record AgencyDirectoryFacetsDto(
    IReadOnlyList<AgencyDirectoryFacetDto> Governorates,
    IReadOnlyList<AgencyDirectoryFacetDto> Districts,
    IReadOnlyList<AgencyDirectoryFacetDto> Neighborhoods,
    int TotalCount);

public sealed record AgencyDirectoryFacetDto(int Id, int Count);

/// <summary>The office as shown on one of its listings.</summary>
public sealed record AgencyListingBadgeDto(
    string Name,
    string Slug,
    string? LogoUrl,
    bool IsVerified,
    double RatingAverage,
    int RatingCount,
    bool IsFoundingOffice = false);

/// <summary>An office in the admin verification list.</summary>
public sealed record AdminAgencySummaryDto(
    Guid Id,
    string Name,
    string Slug,
    bool IsActive,
    AgencyVerificationStatus VerificationStatus,
    DateTime? VerifiedAt,
    string? LicenseNumber,
    string? ContactPhone,
    string? ContactEmail,
    int? GovernorateId,
    Guid OwnerUserId,
    string OwnerName,
    int MemberCount,
    int ActiveListingCount,
    DateTime CreatedAt,
    /// <summary>Null = never granted the Founding Office badge.</summary>
    HudhudNestApi.Domain.Agencies.Enums.FoundingOfficeBadgeStatus? FoundingStatus = null);

public sealed record AdminAgencyFilter(
    string? Search = null,
    AgencyVerificationStatus? Status = null,
    int Page = 1,
    int PageSize = 20);

public sealed record AgencyVerificationEventDto(
    Guid Id,
    AgencyVerificationStatus FromStatus,
    AgencyVerificationStatus ToStatus,
    Guid ActorUserId,
    string ActorName,
    string Reason,
    DateTime CreatedAt);

/// <summary>
/// Read side of the offices directory. Kept apart from <see cref="Interfaces.IAgencyRepository"/>, which
/// loads tracked aggregates for commands; everything here is an untracked projection.
/// </summary>
public interface IAgencyDirectoryReader
{
    /// <summary>
    /// Public directory page. Only offices that are active and whose owner's plan is current or still inside
    /// the 30-day grace period (the same rule the plan-suspension sweep uses) are listed. Two database
    /// commands: the count and the page.
    /// </summary>
    Task<PagedResult<AgencyDirectoryItemDto>> SearchAsync(AgencyDirectoryFilter filter, CancellationToken ct = default);

    /// <summary>Place counts over the listed offices: governorates always, districts for the given
    /// governorate, neighborhoods for the given district.</summary>
    Task<AgencyDirectoryFacetsDto> GetFacetsAsync(int? governorateId, int? districtId, CancellationToken ct = default);

    /// <summary>Name, link, logo, verification and rating of an ACTIVE office, for the office card on a listing
    /// page; null for an unknown or deactivated office. One database command.</summary>
    Task<AgencyListingBadgeDto?> GetListingBadgeAsync(Guid agencyId, CancellationToken ct = default);

    /// <summary>True when the office holds the Founding Office badge now (one indexed lookup).</summary>
    Task<bool> IsFoundingOfficeAsync(Guid agencyId, CancellationToken ct = default);

    /// <summary>An office's current branches, main first then oldest first. One database command.</summary>
    Task<IReadOnlyList<AgencyBranchDto>> GetBranchesAsync(Guid agencyId, CancellationToken ct = default);

    /// <summary>Branches with coordinates of listed offices inside the box, at most <paramref name="limit"/>.</summary>
    Task<AgencyMapResultDto> GetMapMarkersAsync(
        double minLat, double minLng, double maxLat, double maxLng, bool verifiedOnly, int limit, CancellationToken ct = default);

    /// <summary>Live listings attributed to one office, split by kind (sale, rent, short stay, investment).
    /// The same rule and the same numbers as the directory card and the admin list.</summary>
    Task<OfficeListingCountsDto> GetListingCountsAsync(Guid agencyId, CancellationToken ct = default);

    Task<PagedResult<AdminAgencySummaryDto>> SearchForAdminAsync(AdminAgencyFilter filter, CancellationToken ct = default);

    Task<AdminAgencySummaryDto?> GetForAdminAsync(Guid agencyId, CancellationToken ct = default);

    Task<IReadOnlyList<AgencyVerificationEventDto>> GetVerificationHistoryAsync(Guid agencyId, CancellationToken ct = default);
}
