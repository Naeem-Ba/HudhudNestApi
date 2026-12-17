using MediatR;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.DTOs;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Application.Listings.Mappers;
using HudhudNestApi.Application.Listings.Views;

namespace HudhudNestApi.Application.Listings.Queries.GetMyProperties;

public sealed class GetMyPropertiesQueryHandler
    : IRequestHandler<GetMyPropertiesQuery, IReadOnlyList<PropertyDto>>
{
    private readonly IPropertyRepository _repository;
    private readonly IListingViewRepository _views;
    private readonly IImageDeliveryService _images;

    public GetMyPropertiesQueryHandler(IPropertyRepository repository, IListingViewRepository views, IImageDeliveryService images)
    {
        _repository = repository;
        _views = views;
        _images = images;
    }

    public async Task<IReadOnlyList<PropertyDto>> Handle(
        GetMyPropertiesQuery request,
        CancellationToken cancellationToken)
    {
        var properties = await _repository.GetByOwnerAsync(
            request.OwnerId,
            cancellationToken);

        // One clock reading for the whole list, so two listings whose featured windows
        // straddle "now" are not judged against two different instants in one response.
        var asOfUtc = DateTime.UtcNow;

        var dtos = properties.Select(property => PropertyMapper.ToDto(property, asOfUtc, revealExactLocation: true, includeVideo: false, images: _images)).ToList();
        await _views.ApplyViewCountsAsync(dtos, cancellationToken);
        return dtos;
    }
}
