using MediatR;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Investments.Entities;

namespace HudhudNestApi.Application.Investments.Commands.SetInvestmentProjectFinancials;

public sealed class SetInvestmentProjectFinancialsCommandHandler
    : IRequestHandler<SetInvestmentProjectFinancialsCommand>
{
    private readonly IInvestmentProjectRepository _projects;
    private readonly IInvestmentProjectFinancialsRepository _financials;
    private readonly IUnitOfWork _uow;
    private readonly IAuditLogService _auditLog;

    public SetInvestmentProjectFinancialsCommandHandler(
        IInvestmentProjectRepository projects,
        IInvestmentProjectFinancialsRepository financials,
        IUnitOfWork uow,
        IAuditLogService auditLog)
    {
        _projects = projects;
        _financials = financials;
        _uow = uow;
        _auditLog = auditLog;
    }

    public async Task Handle(SetInvestmentProjectFinancialsCommand request, CancellationToken ct)
    {
        var projectExists = await _projects.GetByIdAsync(request.InvestmentProjectId, ct) is not null;
        if (!projectExists)
            throw new NotFoundException($"Investment project {request.InvestmentProjectId} was not found.");

        var financials = await _financials.GetByProjectIdAsync(request.InvestmentProjectId, ct);
        var isNew = financials is null;
        var before = financials is null ? null : Snapshot(financials);
        financials ??= InvestmentProjectFinancials.Create(request.InvestmentProjectId);

        financials.UpdateCosts(
            request.PurchasePrice,
            request.RenovationCost,
            request.ConstructionCost,
            request.Taxes,
            request.NotaryCost,
            request.BrokerCost,
            request.FinancingCost,
            request.OperatingCost,
            request.ContingencyReserve);

        financials.UpdateRevenueProjections(request.ExpectedRevenue, request.ExpectedProfit);

        if (isNew)
            _financials.Add(financials);

        await _uow.SaveChangesAsync(ct);

        // Audit INV-06: who changed which figure from what to what. Figures only, no personal data.
        await _auditLog.LogAsync(
            request.PerformedByUserId,
            AuditActions.InvestmentFinancialsChangedByAdmin,
            request.IpAddress,
            oldValue: before,
            newValue: Snapshot(financials, request.InvestmentProjectId),
            ct);
    }

    private static string Snapshot(InvestmentProjectFinancials f, Guid? projectId = null) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            projectId = projectId ?? f.InvestmentProjectId,
            f.PurchasePrice,
            f.RenovationCost,
            f.ConstructionCost,
            f.Taxes,
            f.NotaryCost,
            f.BrokerCost,
            f.FinancingCost,
            f.OperatingCost,
            f.ContingencyReserve,
            f.ExpectedRevenue,
            f.ExpectedProfit,
        });
}
