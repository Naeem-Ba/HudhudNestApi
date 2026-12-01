using MediatR;
using HudhudNestApi.Application.Investments.DTOs;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Application.Investments.Services;

namespace HudhudNestApi.Application.Investments.AgencyOffice;

public sealed record GetAgencyInvestmentsQuery(Guid UserId) : IRequest<IReadOnlyList<AgencyInvestmentListDto>>;

public sealed class GetAgencyInvestmentsQueryHandler
    : IRequestHandler<GetAgencyInvestmentsQuery, IReadOnlyList<AgencyInvestmentListDto>>
{
    private readonly AgencyInvestmentAccess _access;
    private readonly IInvestmentProjectRepository _projects;

    public GetAgencyInvestmentsQueryHandler(AgencyInvestmentAccess access, IInvestmentProjectRepository projects)
    {
        _access = access;
        _projects = projects;
    }

    public async Task<IReadOnlyList<AgencyInvestmentListDto>> Handle(GetAgencyInvestmentsQuery request, CancellationToken ct)
    {
        var actor = await _access.ResolveAsync(request.UserId, requireOwner: false, ct);
        return await _projects.GetAgencyListAsync(actor.Agency.Id, ct);
    }
}
