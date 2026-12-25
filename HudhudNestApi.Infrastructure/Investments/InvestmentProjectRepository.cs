using HudhudNestApi.Infrastructure.Agencies;
using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Investments.DTOs;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Investments.Entities;
using HudhudNestApi.Domain.Investments.Enums;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Application.Common.Paging;

namespace HudhudNestApi.Infrastructure.Investments;

public sealed class InvestmentProjectRepository : IInvestmentProjectRepository
{
    private readonly AppDbContext _db;

    public InvestmentProjectRepository(AppDbContext db) => _db = db;

    public Task<InvestmentProject?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        _db.InvestmentProjects.FirstOrDefaultAsync(p => p.Id == id, ct);

    public void Add(InvestmentProject project) => _db.InvestmentProjects.Add(project);

    public Task<bool> HasOtherOpenProjectForPropertyAsync(Guid propertyId, Guid? exceptProjectId, CancellationToken ct = default) =>
        _db.InvestmentProjects.AnyAsync(
            p => p.PropertyId == propertyId
                 && p.Id != exceptProjectId
                 && p.Status != InvestmentProjectStatus.Closed
                 && p.Status != InvestmentProjectStatus.Rejected,
            ct);

    public async Task<PagedResult<InvestmentProjectListDto>> GetPublishedListAsync(
        InvestmentProjectFilterDto filter,
        CancellationToken ct = default)
    {
        // "Live" here is the same rule as OfficeListingRules.LiveInvestments (an office's investment count); a test
        // pins that an office's count equals this list's total for that office.
        var query = Live().Where(x => x.Project.Status == InvestmentProjectStatus.Published && x.Property.TakenDownAt == null);
        query = ApplyPublicFilters(query, filter);

        var totalCount = await query.CountAsync(ct);

        var items = await query
            .OrderByDescending(x => x.Project.PublishedAt)
            .SkipPage(filter.Page, filter.PageSize)
            .Take(filter.PageSize)
            .Select(ToListDtoExpression())
            .ToListAsync(ct);

        return new PagedResult<InvestmentProjectListDto>
        {
            Items = items,
            TotalCount = totalCount,
            Page = filter.Page,
            PageSize = filter.PageSize,
        };
    }

    public async Task<InvestmentProjectDetailsDto?> GetPublishedDetailsAsync(Guid id, CancellationToken ct = default)
    {
        var details = await Live()
            .Where(x => x.Project.Id == id && x.Project.Status == InvestmentProjectStatus.Published && x.Property.TakenDownAt == null)
            .Select(ToDetailsDtoExpression())
            .FirstOrDefaultAsync(ct);

        if (details is null || details.PropertyLatitude is null && details.PropertyLongitude is null)
            return details;

        // Investment audit 2026-12-01 (INV-01): an owner who hid the exact spot of the property gets the same
        // protection here as on every other public output (the exact pin stays on the admin view).
        var hideExactLocation = await _db.Properties.AsNoTracking()
            .Where(p => p.Id == details.PropertyId)
            .Select(p => p.HideExactLocation || p.AgencyId == null)
            .FirstOrDefaultAsync(ct);

        return hideExactLocation
            ? details with
            {
                PropertyLatitude = LocationPrivacy.Approximate(details.PropertyLatitude),
                PropertyLongitude = LocationPrivacy.Approximate(details.PropertyLongitude),
            }
            : details;
    }

    public Task<InvestmentProjectListDto?> GetListItemAsync(Guid id, CancellationToken ct = default) =>
        Joined()
            .Where(x => x.Project.Id == id)
            .Select(ToListDtoExpression())
            .FirstOrDefaultAsync(ct);

    public async Task<PagedResult<AdminInvestmentProjectListDto>> GetAdminListAsync(
        AdminInvestmentProjectFilterDto filter,
        CancellationToken ct = default)
    {
        var query = _db.InvestmentProjects.AsQueryable();

        if (filter.Status.HasValue)
            query = query.Where(p => p.Status == filter.Status.Value);

        if (filter.ProjectType.HasValue)
            query = query.Where(p => p.ProjectType == filter.ProjectType.Value);

        if (!string.IsNullOrWhiteSpace(filter.Search))
            query = query.Where(p => EF.Functions.ILike(p.Title, $"%{EscapeLike(filter.Search.Trim())}%", LikeEscape));

        var totalCount = await query.CountAsync(ct);

        var items = await query
            .OrderByDescending(p => p.CreatedAt)
            .SkipPage(filter.Page, filter.PageSize)
            .Take(filter.PageSize)
            .Select(p => new AdminInvestmentProjectListDto(
                p.Id, p.Title, p.Status, p.ProjectType, p.OwnerUserId,
                p.TargetAmount, p.RaisedAmount, p.CreatedAt, p.PublishedAt,
                _db.InvestmentInterests.Count(i => i.InvestmentProjectId == p.Id && i.Status == InvestmentInterestStatus.Active),
                p.OfferingAgencyId,
                _db.Agencies.Where(a => a.Id == p.OfferingAgencyId).Select(a => a.Name).FirstOrDefault(),
                p.OwnershipVerifiedAt != null))
            .ToListAsync(ct);

        return new PagedResult<AdminInvestmentProjectListDto>
        {
            Items = items,
            TotalCount = totalCount,
            Page = filter.Page,
            PageSize = filter.PageSize,
        };
    }

    public Task<InvestmentProjectDetailsDto?> GetDetailsForAdminAsync(Guid id, CancellationToken ct = default) =>
        Joined()
            .Where(x => x.Project.Id == id)
            .Select(ToDetailsDtoExpression())
            .FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<AgencyInvestmentListDto>> GetAgencyListAsync(Guid agencyId, CancellationToken ct = default) =>
        await (
            from project in _db.InvestmentProjects.AsNoTracking()
            join property in _db.Properties.AsNoTracking() on project.PropertyId equals property.Id
            where project.OfferingAgencyId == agencyId
            orderby project.CreatedAt descending
            select new AgencyInvestmentListDto(
                project.Id,
                project.PropertyId,
                property.Title,
                project.Title,
                project.Status,
                project.ProjectType,
                project.TargetAmount,
                project.Currency,
                project.CreatedAt,
                project.PublishedAt,
                project.RejectionReason,
                project.OwnershipVerifiedAt != null,
                project.Status == InvestmentProjectStatus.Draft || project.Status == InvestmentProjectStatus.Rejected))
        .ToListAsync(ct);

    /// <summary>
    /// Deliberately a POCO, not a <c>ValueTuple</c>/anonymous-tuple projection: composing further
    /// <c>.Where()</c> calls on a queryable already projected to a <c>(T1, T2)</c> tuple made EF
    /// Core re-materialize the tuple mid-query and fail to translate the result ("could not be
    /// translated" against Postgres — caught by a real HTTP integration test in Phase 2; the
    /// Application-layer unit tests never exercise this because they mock the repository). A
    /// named class composes cleanly through multiple chained `.Where()`s.
    /// </summary>
    private sealed class ProjectWithProperty
    {
        public required InvestmentProject Project { get; init; }
        public required Property Property { get; init; }
        public Agency? Agency { get; init; }
    }

    private IQueryable<ProjectWithProperty> Joined() => Joined(_db.InvestmentProjects);

    private IQueryable<ProjectWithProperty> Live() => Joined(OfficeListingRules.LiveInvestments(_db));

    private IQueryable<ProjectWithProperty> Joined(IQueryable<InvestmentProject> projects) =>
        from project in projects.AsNoTracking()
        join property in _db.Properties.AsNoTracking() on project.PropertyId equals property.Id
        join agency in _db.Agencies.AsNoTracking() on project.OfferingAgencyId equals (Guid?)agency.Id into agencies
        from agency in agencies.DefaultIfEmpty()
        select new ProjectWithProperty { Project = project, Property = property, Agency = agency };

    private const string LikeEscape = "\\";

    /// <summary>A user's % or _ is text, not a wildcard (the search box would otherwise match everything).</summary>
    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static IQueryable<ProjectWithProperty> ApplyPublicFilters(
        IQueryable<ProjectWithProperty> query,
        InvestmentProjectFilterDto filter)
    {
        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            query = query.Where(x =>
                EF.Functions.ILike(x.Project.Title, $"%{EscapeLike(filter.Search.Trim())}%", LikeEscape) ||
                (x.Project.ShortDescription != null && EF.Functions.ILike(x.Project.ShortDescription, $"%{EscapeLike(filter.Search.Trim())}%", LikeEscape)));
        }

        if (filter.AgencyId.HasValue)
            query = query.Where(x => x.Project.OfferingAgencyId == filter.AgencyId.Value);

        if (filter.ProjectType.HasValue)
            query = query.Where(x => x.Project.ProjectType == filter.ProjectType.Value);

        if (filter.RiskLevel.HasValue)
            query = query.Where(x => x.Project.RiskLevel == filter.RiskLevel.Value);

        if (filter.MinTermMonths.HasValue)
            query = query.Where(x => x.Project.InvestmentTermMonths >= filter.MinTermMonths.Value);

        if (filter.MaxTermMonths.HasValue)
            query = query.Where(x => x.Project.InvestmentTermMonths <= filter.MaxTermMonths.Value);

        if (filter.MinTargetAmount.HasValue)
            query = query.Where(x => x.Project.TargetAmount >= filter.MinTargetAmount.Value);

        if (filter.MaxTargetAmount.HasValue)
            query = query.Where(x => x.Project.TargetAmount <= filter.MaxTargetAmount.Value);

        if (filter.MinExpectedReturn.HasValue)
            query = query.Where(x => x.Project.ExpectedReturnMax >= filter.MinExpectedReturn.Value);

        if (!string.IsNullOrWhiteSpace(filter.City))
            query = query.Where(x => EF.Functions.ILike(x.Property.City, $"%{EscapeLike(filter.City.Trim())}%", LikeEscape));

        return query;
    }

    private static System.Linq.Expressions.Expression<Func<ProjectWithProperty, InvestmentProjectListDto>>
        ToListDtoExpression() => x => new InvestmentProjectListDto(
            x.Project.Id,
            x.Project.Title,
            x.Project.ShortDescription,
            x.Project.ProjectType,
            x.Project.Status,
            x.Property.City,
            x.Property.CountryCode,
            x.Property.Images.Where(i => i.IsMain).Select(i => i.Url).FirstOrDefault(),
            x.Project.TargetAmount,
            x.Project.RaisedAmount,
            x.Project.MinimumInvestment,
            x.Project.MaximumInvestment,
            x.Project.Currency,
            x.Project.InvestmentTermMonths,
            x.Project.ExpectedReturnMin,
            x.Project.ExpectedReturnMax,
            x.Project.RiskLevel,
            x.Project.PublishedAt);

    private static System.Linq.Expressions.Expression<Func<ProjectWithProperty, InvestmentProjectDetailsDto>>
        ToDetailsDtoExpression() => x => new InvestmentProjectDetailsDto(
            x.Project.Id,
            x.Project.PropertyId,
            x.Project.Title,
            x.Project.ShortDescription,
            x.Project.Description,
            x.Project.ProjectType,
            x.Project.Status,
            x.Property.Title,
            x.Property.City,
            x.Property.CountryCode,
            x.Property.Latitude,
            x.Property.Longitude,
            x.Property.Images.Where(i => i.IsMain).Select(i => i.Url).FirstOrDefault(),
            x.Project.TargetAmount,
            x.Project.RaisedAmount,
            x.Project.MinimumInvestment,
            x.Project.MaximumInvestment,
            x.Project.Currency,
            x.Project.InvestmentTermMonths,
            x.Project.ExpectedReturnMin,
            x.Project.ExpectedReturnMax,
            x.Project.RiskLevel,
            x.Project.StartDate,
            x.Project.EndDate,
            x.Project.PublishedAt,
            x.Agency == null
                ? null
                : new InvestmentOfferingPartyDto(
                    x.Agency.Id, x.Agency.Name, x.Agency.Slug,
                    x.Agency.VerificationStatus == AgencyVerificationStatus.Verified));
}
