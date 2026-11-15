using MediatR;
using HudhudNestApi.Application.Listings.DTOs;
using HudhudNestApi.Application.Listings.Interfaces;

namespace HudhudNestApi.Application.Listings.Queries.GetAvailableFloors;

public sealed class GetAvailableFloorsQueryHandler : IRequestHandler<GetAvailableFloorsQuery, AvailableFloorsDto>
{
    private readonly IPropertyRepository _repo;

    public GetAvailableFloorsQueryHandler(IPropertyRepository repo) => _repo = repo;

    public Task<AvailableFloorsDto> Handle(GetAvailableFloorsQuery request, CancellationToken cancellationToken)
        => _repo.GetAvailableFloorsAsync(request.Filter, cancellationToken);
}
