using MediatR;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Application.Investments.Services;

namespace HudhudNestApi.Application.Investments.Commands.ApproveInvestmentProject;

public sealed class ApproveInvestmentProjectCommandHandler : IRequestHandler<ApproveInvestmentProjectCommand>
{
    private readonly IInvestmentProjectRepository _projects;
    private readonly IAgencyRepository _agencies;
    private readonly IUnitOfWork _uow;
    private readonly InvestmentOfficeNotifier _officeNotifier;

    public ApproveInvestmentProjectCommandHandler(
        IInvestmentProjectRepository projects, IAgencyRepository agencies, IUnitOfWork uow, InvestmentOfficeNotifier officeNotifier)
    {
        _projects = projects;
        _agencies = agencies;
        _uow = uow;
        _officeNotifier = officeNotifier;
    }

    public async Task Handle(ApproveInvestmentProjectCommand request, CancellationToken ct)
    {
        var project = await _projects.GetByIdAsync(request.Id, ct)
            ?? throw new NotFoundException($"Investment project {request.Id} was not found.");

        InvestmentOfferingGate.EnsureActorIsNotCreator(project, request.ActorUserId, "اعتماد");
        await InvestmentOfferingGate.EnsureReadyToApproveAsync(project, _agencies, ct);

        project.Approve();
        await _uow.SaveChangesAsync(ct);

        await _officeNotifier.NotifyApprovedAsync(project, ct);
    }
}
