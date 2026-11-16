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
    int PageSize = 20);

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
    DateTime CreatedAt);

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
    int RatingCount);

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
    DateTime CreatedAt);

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

    /// <summary>Live listings attributed to one office: on-market properties plus published short stays.</summary>
    Task<int> CountActiveListingsAsync(Guid agencyId, CancellationToken ct = default);

    Task<PagedResult<AdminAgencySummaryDto>> SearchForAdminAsync(AdminAgencyFilter filter, CancellationToken ct = default);

    Task<AdminAgencySummaryDto?> GetForAdminAsync(Guid agencyId, CancellationToken ct = default);

    Task<IReadOnlyList<AgencyVerificationEventDto>> GetVerificationHistoryAsync(Guid agencyId, CancellationToken ct = default);
}
