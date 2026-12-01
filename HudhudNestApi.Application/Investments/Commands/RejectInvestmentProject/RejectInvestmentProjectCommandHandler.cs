using MediatR;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Application.Investments.Services;

namespace HudhudNestApi.Application.Investments.Commands.RejectInvestmentProject;

public sealed class RejectInvestmentProjectCommandHandler : IRequestHandler<RejectInvestmentProjectCommand>
{
    private readonly IInvestmentProjectRepository _projects;
    private readonly IUnitOfWork _uow;
    private readonly InvestmentOfficeNotifier _officeNotifier;

    public RejectInvestmentProjectCommandHandler(
        IInvestmentProjectRepository projects, IUnitOfWork uow, InvestmentOfficeNotifier officeNotifier)
    {
        _projects = projects;
        _uow = uow;
        _officeNotifier = officeNotifier;
    }

    public async Task Handle(RejectInvestmentProjectCommand request, CancellationToken ct)
    {
        var project = await _projects.GetByIdAsync(request.Id, ct)
            ?? throw new NotFoundException($"Investment project {request.Id} was not found.");

        project.Reject(request.Reason);
        await _uow.SaveChangesAsync(ct);

        await _officeNotifier.NotifyReturnedAsync(project, project.RejectionReason ?? request.Reason, ct);
    }
}
