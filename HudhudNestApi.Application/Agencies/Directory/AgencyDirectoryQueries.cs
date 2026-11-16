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
    public const double MaxRadiusKm = 50;
    public const double DefaultRadiusKm = 10;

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

        // Near me: the point comes as a pair, inside the same 50 km ceiling as the listings' nearby search.
        RuleFor(x => x.Filter)
            .Must(f => f.Latitude.HasValue == f.Longitude.HasValue)
            .WithMessage("latitude and longitude come together.")
            .OverridePropertyName("latitude");
        RuleFor(x => x.Filter.Latitude).InclusiveBetween(-90, 90).When(x => x.Filter.Latitude.HasValue)
            .OverridePropertyName("latitude");
        RuleFor(x => x.Filter.Longitude).InclusiveBetween(-180, 180).When(x => x.Filter.Longitude.HasValue)
            .OverridePropertyName("longitude");
        RuleFor(x => x.Filter.RadiusKm)
            .Must(r => r > 0 && r <= MaxRadiusKm).When(x => x.Filter.RadiusKm.HasValue)
            .WithMessage($"radiusKm must be greater than 0 and at most {MaxRadiusKm}.")
            .OverridePropertyName("radiusKm");
        RuleFor(x => x.Filter.Sort)
            .Must((query, sort) => sort != AgencyDirectorySort.Nearest || query.Filter.IsNearby)
            .WithMessage("sort=Nearest needs latitude and longitude.")
            .OverridePropertyName("sort");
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
            RadiusKm = request.Filter.IsNearby
                ? request.Filter.RadiusKm ?? SearchAgencyDirectoryQueryValidator.DefaultRadiusKm
                : null,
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

/// <summary>Branches of listed offices inside a box, for the offices map (GET /api/agencies/map).</summary>
public sealed record GetAgencyMapQuery(double MinLat, double MinLng, double MaxLat, double MaxLng, bool VerifiedOnly)
    : IRequest<AgencyMapResultDto>;

public sealed class GetAgencyMapQueryValidator : AbstractValidator<GetAgencyMapQuery>
{
    /// <summary>About the size of Syria plus its neighbours; a bigger box is not a map view, it is a dump.</summary>
    public const double MaxSpanDegrees = 12;

    public GetAgencyMapQueryValidator()
    {
        RuleFor(x => x.MinLat).InclusiveBetween(-90, 90).OverridePropertyName("minLat");
        RuleFor(x => x.MaxLat).InclusiveBetween(-90, 90).OverridePropertyName("maxLat");
        RuleFor(x => x.MinLng).InclusiveBetween(-180, 180).OverridePropertyName("minLng");
        RuleFor(x => x.MaxLng).InclusiveBetween(-180, 180).OverridePropertyName("maxLng");
        RuleFor(x => x).Must(q => q.MinLat < q.MaxLat && q.MinLng < q.MaxLng)
            .WithMessage("The box must have min below max.").OverridePropertyName("minLat");
        RuleFor(x => x).Must(q => q.MaxLat - q.MinLat <= MaxSpanDegrees && q.MaxLng - q.MinLng <= MaxSpanDegrees)
            .WithMessage($"The box may span at most {MaxSpanDegrees} degrees.").OverridePropertyName("maxLat");
    }
}

public sealed class GetAgencyMapQueryHandler : IRequestHandler<GetAgencyMapQuery, AgencyMapResultDto>
{
    public const int MarkerLimit = 500;

    private readonly IAgencyDirectoryReader _reader;

    public GetAgencyMapQueryHandler(IAgencyDirectoryReader reader) => _reader = reader;

    public Task<AgencyMapResultDto> Handle(GetAgencyMapQuery request, CancellationToken ct)
        => _reader.GetMapMarkersAsync(
            request.MinLat, request.MinLng, request.MaxLat, request.MaxLng, request.VerifiedOnly, MarkerLimit, ct);
}
