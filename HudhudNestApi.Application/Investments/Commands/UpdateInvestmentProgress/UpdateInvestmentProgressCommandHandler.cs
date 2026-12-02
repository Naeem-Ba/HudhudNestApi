using MediatR;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Domain.Audit.Constants;

namespace HudhudNestApi.Application.Investments.Commands.UpdateInvestmentProgress;

public sealed class UpdateInvestmentProgressCommandHandler : IRequestHandler<UpdateInvestmentProgressCommand>
{
    private readonly IInvestmentProjectRepository _projects;
    private readonly IUnitOfWork _uow;
    private readonly IAuditLogService _auditLog;

    public UpdateInvestmentProgressCommandHandler(
        IInvestmentProjectRepository projects, IUnitOfWork uow, IAuditLogService auditLog)
    {
        _projects = projects;
        _uow = uow;
        _auditLog = auditLog;
    }

    public async Task Handle(UpdateInvestmentProgressCommand request, CancellationToken ct)
    {
        var project = await _projects.GetByIdAsync(request.Id, ct)
            ?? throw new NotFoundException($"Investment project {request.Id} was not found.");

        var before = project.RaisedAmount;
        project.UpdateProgress(request.RaisedAmount);
        await _uow.SaveChangesAsync(ct);

        // Audit INV-06: the "raised" figure investors see is typed by staff, so every change is attributable.
        await _auditLog.LogAsync(
            request.PerformedByUserId,
            AuditActions.InvestmentProgressChangedByAdmin,
            request.IpAddress,
            oldValue: System.Text.Json.JsonSerializer.Serialize(new { projectId = project.Id, raisedAmount = before }),
            newValue: System.Text.Json.JsonSerializer.Serialize(new { projectId = project.Id, raisedAmount = project.RaisedAmount }),
            ct);
    }
}
