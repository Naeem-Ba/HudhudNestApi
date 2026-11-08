using MediatR;
using HudhudNestApi.Application.Common.Observability;
using HudhudNestApi.Application.Listings.DTOs;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Application.Properties.DTOs;

namespace HudhudNestApi.Application.Listings.Queries.SearchPropertiesNearby;

public sealed class SearchPropertiesNearbyQueryHandler
    : IRequestHandler<SearchPropertiesNearbyQuery, PagedResult<GeoPropertySearchResultDto>>
{
    private readonly IPropertyGeoSearchRepository _repository;

    public SearchPropertiesNearbyQueryHandler(IPropertyGeoSearchRepository repository)
    {
        _repository = repository;
    }

    public async Task<PagedResult<GeoPropertySearchResultDto>> Handle(
        SearchPropertiesNearbyQuery request,
        CancellationToken cancellationToken)
    {
        var result = await _repository.SearchNearbyAsync(request.Filter, cancellationToken);
        ApplicationTelemetry.RecordProductEvent(ApplicationTelemetry.ProductEvents.ListingSearch, "nearby");
        return result;
    }
}

