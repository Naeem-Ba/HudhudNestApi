using MediatR;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Investments.Interfaces;

namespace HudhudNestApi.Application.Investments.Commands.AssignInvestmentOfferingAgency;

public sealed class AssignInvestmentOfferingAgencyCommandHandler : IRequestHandler<AssignInvestmentOfferingAgencyCommand>
{
    private readonly IInvestmentProjectRepository _projects;
    private readonly IAgencyRepository _agencies;
    private readonly IUnitOfWork _uow;

    public AssignInvestmentOfferingAgencyCommandHandler(
        IInvestmentProjectRepository projects, IAgencyRepository agencies, IUnitOfWork uow)
    {
        _projects = projects;
        _agencies = agencies;
        _uow = uow;
    }

    public async Task Handle(AssignInvestmentOfferingAgencyCommand request, CancellationToken ct)
    {
        var project = await _projects.GetByIdAsync(request.Id, ct)
            ?? throw new NotFoundException($"Investment project {request.Id} was not found.");

        var agency = await _agencies.GetByIdAsync(request.AgencyId, ct)
            ?? throw new NotFoundException($"Agency {request.AgencyId} was not found.");
        if (!agency.IsActive)
            throw new ConflictException("الجهة العارضة معطّلة.");

        project.AssignOfferingAgency(agency.Id);
        await _uow.SaveChangesAsync(ct);
    }
}
