using FluentValidation;
using MediatR;
using HudhudNestApi.Application.Properties.DTOs;

namespace HudhudNestApi.Application.Agencies.Directory;

/// <summary>Public offices directory (GET /api/agencies).</summary>
public sealed record SearchAgencyDirectoryQuery(AgencyDirectoryFilter Filter)
    : IRequest<PagedResult<AgencyDirectoryItemDto>>;

public sealed class SearchAgencyDirectoryQueryValidator : AbstractValidator<SearchAgencyDirectoryQuery>
{
    public const int MaxPageSize = 50;
    public const int MaxSearchLength = 100;

    public SearchAgencyDirectoryQueryValidator()
    {
        RuleFor(x => x.Filter.Page).GreaterThanOrEqualTo(1).LessThanOrEqualTo(1000)
            .OverridePropertyName("page");
        RuleFor(x => x.Filter.PageSize).InclusiveBetween(1, MaxPageSize)
            .OverridePropertyName("pageSize");
        RuleFor(x => x.Filter.Search).MaximumLength(MaxSearchLength)
            .OverridePropertyName("search");
        RuleFor(x => x.Filter.MinRating).InclusiveBetween(1, 5).When(x => x.Filter.MinRating.HasValue)
            .OverridePropertyName("minRating");
        RuleFor(x => x.Filter.Deal).IsInEnum().When(x => x.Filter.Deal.HasValue)
            .OverridePropertyName("deal");
        RuleFor(x => x.Filter.Sort).IsInEnum()
            .OverridePropertyName("sort");
        RuleFor(x => x.Filter.GovernorateId).GreaterThan(0).When(x => x.Filter.GovernorateId.HasValue)
            .OverridePropertyName("governorateId");
        RuleFor(x => x.Filter.DistrictId).GreaterThan(0).When(x => x.Filter.DistrictId.HasValue)
            .OverridePropertyName("districtId");
        RuleFor(x => x.Filter.NeighborhoodId).GreaterThan(0).When(x => x.Filter.NeighborhoodId.HasValue)
            .OverridePropertyName("neighborhoodId");
        RuleFor(x => x.Filter.PropertyTypeId).GreaterThan(0).When(x => x.Filter.PropertyTypeId.HasValue)
            .OverridePropertyName("propertyTypeId");
    }
}

public sealed class SearchAgencyDirectoryQueryHandler
    : IRequestHandler<SearchAgencyDirectoryQuery, PagedResult<AgencyDirectoryItemDto>>
{
    private readonly IAgencyDirectoryReader _reader;

    public SearchAgencyDirectoryQueryHandler(IAgencyDirectoryReader reader) => _reader = reader;

    public Task<PagedResult<AgencyDirectoryItemDto>> Handle(SearchAgencyDirectoryQuery request, CancellationToken ct)
    {
        var filter = request.Filter with
        {
            Search = string.IsNullOrWhiteSpace(request.Filter.Search) ? null : request.Filter.Search.Trim(),
        };
        return _reader.SearchAsync(filter, ct);
    }
}

/// <summary>Place counts for the directory's cascading location filters (GET /api/agencies/directory/facets).</summary>
public sealed record GetAgencyDirectoryFacetsQuery(int? GovernorateId, int? DistrictId)
    : IRequest<AgencyDirectoryFacetsDto>;

public sealed class GetAgencyDirectoryFacetsQueryHandler
    : IRequestHandler<GetAgencyDirectoryFacetsQuery, AgencyDirectoryFacetsDto>
{
    private readonly IAgencyDirectoryReader _reader;

    public GetAgencyDirectoryFacetsQueryHandler(IAgencyDirectoryReader reader) => _reader = reader;

    public Task<AgencyDirectoryFacetsDto> Handle(GetAgencyDirectoryFacetsQuery request, CancellationToken ct)
        => _reader.GetFacetsAsync(request.GovernorateId, request.DistrictId, ct);
}
