using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Leads;
using HudhudNestApi.Domain.Agencies.Entities;

namespace HudhudNestApi.Application.Leads;

/// <summary>What the matcher needs: the kind and the place, nothing about the visitor.</summary>
public sealed record LeadMatchRequest(LeadKind Kind, int GovernorateId, int? DistrictId, int? NeighborhoodId);

public sealed record LeadOfficeMatch(Guid AgencyId, LeadMatchLevel Level);

/// <summary>The fields of a listing a lead can derive its place from. A short stay is not a lead target.</summary>
public sealed record LeadPropertyInfo(
    Guid Id, string Title, Guid? AgencyId, bool IsOnMarket, bool AllowsBuy, bool AllowsRent,
    int? GovernorateId, int? DistrictId, int? NeighborhoodId, int? PropertyTypeId, string CurrencyCode);

/// <summary>What the office owner's notification needs; never the visitor's personal data.</summary>
public sealed record LeadNotificationTarget(
    Guid AssignmentId, Guid LeadId, Guid AgencyId, string AgencyName, Guid OwnerUserId, string ReferenceCode, LeadKind Kind, int Attempts);

public interface ILeadRepository
{
    Task<PublicLead?> GetByIdempotencyKeyAsync(string key, CancellationToken ct = default);
    Task<PublicLead?> FindRecentDuplicateAsync(string phoneE164, LeadKind kind, Guid? propertyId, int? governorateId, DateTime since, CancellationToken ct = default);
    Task<int> CountByClientSinceAsync(string clientKeyHash, DateTime since, CancellationToken ct = default);
    Task<int> CountByPhoneSinceAsync(string phoneE164, DateTime since, CancellationToken ct = default);
    Task<bool> ReferenceExistsAsync(string referenceCode, CancellationToken ct = default);
    Task<LeadPropertyInfo?> GetPropertyInfoAsync(Guid propertyId, CancellationToken ct = default);

    /// <summary>True when the governorate exists and the district / neighbourhood (when given) belong to it, in order.</summary>
    Task<bool> IsPlaceChainValidAsync(int governorateId, int? districtId, int? neighborhoodId, CancellationToken ct = default);
    Task<bool> PropertyTypeExistsAsync(int propertyTypeId, CancellationToken ct = default);

    Task AddLeadAsync(PublicLead lead, CancellationToken ct = default);
    Task AddAssignmentAsync(LeadAssignment assignment, CancellationToken ct = default);
    Task<PublicLead?> GetLeadForUpdateAsync(Guid leadId, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> GetAssignedAgencyIdsAsync(Guid leadId, CancellationToken ct = default);

    /// <summary>Active administrators: who is told when a request finds no office.</summary>
    Task<IReadOnlyList<Guid>> ListAdminIdsAsync(CancellationToken ct = default);

    /// <summary>The caller's own assignment, only if it belongs to <paramref name="agencyId"/>; null otherwise (never another office's).</summary>
    Task<LeadAssignment?> GetAssignmentOfAgencyForUpdateAsync(Guid assignmentId, Guid agencyId, CancellationToken ct = default);
    Task AddNoteAsync(LeadAssignmentNote note, CancellationToken ct = default);
    Task AddStatusEventAsync(LeadStatusEvent statusEvent, CancellationToken ct = default);

    Task<IReadOnlyList<LeadNotificationTarget>> GetUnnotifiedAsync(Guid? leadId, int maxAttempts, DateTime createdBefore, int take, CancellationToken ct = default);
    Task<LeadAssignment?> GetAssignmentForUpdateAsync(Guid assignmentId, CancellationToken ct = default);

    Task<IReadOnlyList<AgencyCoverageArea>> GetCoverageAreasAsync(Guid agencyId, CancellationToken ct = default);
    Task AddCoverageAreaAsync(AgencyCoverageArea area, CancellationToken ct = default);
    Task<AgencyCoverageArea?> GetCoverageAreaAsync(Guid agencyId, Guid areaId, CancellationToken ct = default);
    void RemoveCoverageArea(AgencyCoverageArea area);
    Task<bool> DistrictBelongsToGovernorateAsync(int districtId, int governorateId, CancellationToken ct = default);
}

/// <summary>Finds the offices a lead goes to. One implementation, one rule set; tests drive it against a real database.</summary>
public interface ILeadOfficeMatcher
{
    /// <summary>Best offices for the place, strongest match first, never one of <paramref name="exclude"/>, at most <paramref name="max"/>.</summary>
    Task<IReadOnlyList<LeadOfficeMatch>> MatchAsync(LeadMatchRequest request, IReadOnlyCollection<Guid> exclude, int max, int minimumCoverage, CancellationToken ct = default);

    /// <summary>Whether this office can take a lead of this kind right now (active, listed, accepting, not blocked).</summary>
    Task<bool> CanReceiveAsync(Guid agencyId, LeadKind kind, CancellationToken ct = default);
}

public interface ILeadClientKey
{
    /// <summary>Keyed hash of the caller address, so abuse limits work without keeping the address.</summary>
    string Hash(string? ipAddress);
}

public interface ILeadChallengeVerifier
{
    bool IsConfigured { get; }
    string? SiteKey { get; }
    Task<bool> VerifyAsync(string? token, string? ipAddress, CancellationToken ct = default);
}

public interface ILeadReader
{
    // Office side. Every method takes the agency of the signed-in member, resolved on the server.
    Task<PagedResult<OfficeLeadListItemDto>> ListForOfficeAsync(Guid agencyId, OfficeLeadFilter filter, CancellationToken ct = default);
    Task<OfficeLeadStatsDto> OfficeStatsAsync(Guid agencyId, CancellationToken ct = default);
    Task<OfficeLeadDetailDto?> OfficeDetailAsync(Guid agencyId, Guid assignmentId, CancellationToken ct = default);

    // Admin side.
    Task<PagedResult<AdminLeadListItemDto>> ListForAdminAsync(AdminLeadFilter filter, DateTime nowUtc, CancellationToken ct = default);
    Task<AdminLeadDetailDto?> AdminDetailAsync(Guid leadId, CancellationToken ct = default);
    Task<AdminLeadStatsDto> AdminStatsAsync(int days, DateTime nowUtc, CancellationToken ct = default);
    Task<PagedResult<AdminOfficeLeadPerformanceDto>> AdminOfficesAsync(string? search, bool blockedOnly, int page, int pageSize, CancellationToken ct = default);
}
