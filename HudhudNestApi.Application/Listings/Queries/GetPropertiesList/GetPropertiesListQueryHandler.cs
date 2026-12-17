using MediatR;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Observability;
using HudhudNestApi.Application.Listings.DTOs;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Application.Listings.Mappers;
using HudhudNestApi.Application.Properties.DTOs;

namespace HudhudNestApi.Application.Listings.Queries.GetPropertiesList;

/// <summary>
/// Public, paginated listing search. Filtering, and the featured-first default ordering,
/// happen in the repository — this handler only shapes the result.
/// </summary>
public sealed class GetPropertiesListQueryHandler
    : IRequestHandler<GetPropertiesListQuery, PagedResult<PropertyDto>>
{
    private readonly IPropertyRepository _repo;
    private readonly IImageDeliveryService _images;

    public GetPropertiesListQueryHandler(IPropertyRepository repo, IImageDeliveryService images)
    {
        _repo = repo;
        _images = images;
    }

    public async Task<PagedResult<PropertyDto>> Handle(
        GetPropertiesListQuery request,
        CancellationToken cancellationToken)
    {
        var (pagedProperties, viewCounts) = await _repo.GetPagedWithViewCountsAsync(
            request.Filter,
            cancellationToken);
        ApplicationTelemetry.RecordProductEvent(ApplicationTelemetry.ProductEvents.ListingSearch, "list");

        // One clock reading for the whole page: two listings whose featured windows straddle
        // "now" must not be judged against two different instants within one response.
        var asOfUtc = DateTime.UtcNow;

        var items = pagedProperties.Items
            .Select(property => PropertyMapper.ToDto(property, asOfUtc, images: _images))
            .ToList();
        foreach (var item in items)
            item.IsPriceNegotiable = null; // detail page only, never in list/card payloads
        var interest = request.Filter.ParseInterestGovernorateIds();
        if (interest.Count > 0)
        {
            foreach (var item in items)
                item.MatchesInterestArea = item.IsFeatured && item.GovernorateId is { } g && interest.Contains(g);
        }
        foreach (var item in items)
            item.ViewCount = viewCounts.TryGetValue(item.Id, out var views) ? views : 0;

        return new PagedResult<PropertyDto>
        {
            Items = items.AsReadOnly(),
            TotalCount = pagedProperties.TotalCount,
            Page = pagedProperties.Page,
            PageSize = pagedProperties.PageSize
        };
    }
}
