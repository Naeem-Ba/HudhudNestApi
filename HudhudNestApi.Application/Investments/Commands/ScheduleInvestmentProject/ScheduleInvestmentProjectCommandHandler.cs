using MediatR;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Application.Investments.Services;

namespace HudhudNestApi.Application.Investments.Commands.ScheduleInvestmentProject;

public sealed class ScheduleInvestmentProjectCommandHandler : IRequestHandler<ScheduleInvestmentProjectCommand>
{
    private readonly IInvestmentProjectRepository _projects;
    private readonly IAgencyRepository _agencies;
    private readonly IUnitOfWork _uow;

    public ScheduleInvestmentProjectCommandHandler(
        IInvestmentProjectRepository projects, IAgencyRepository agencies, IUnitOfWork uow)
    {
        _projects = projects;
        _agencies = agencies;
        _uow = uow;
    }

    public async Task Handle(ScheduleInvestmentProjectCommand request, CancellationToken ct)
    {
        var project = await _projects.GetByIdAsync(request.Id, ct)
            ?? throw new NotFoundException($"Investment project {request.Id} was not found.");

        InvestmentOfferingGate.EnsureActorIsNotCreator(project, request.ActorUserId, "جدولة");
        await InvestmentOfferingGate.EnsureOfficeStillVerifiedAsync(project, _agencies, ct);

        project.Schedule(request.ScheduledPublishAt);
        await _uow.SaveChangesAsync(ct);
    }
}
