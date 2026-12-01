using MediatR;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Investments.Entities;

namespace HudhudNestApi.Application.Investments.Commands.SetInvestmentProjectRiskAssessment;

public sealed class SetInvestmentProjectRiskAssessmentCommandHandler
    : IRequestHandler<SetInvestmentProjectRiskAssessmentCommand>
{
    private readonly IInvestmentProjectRepository _projects;
    private readonly IInvestmentRiskAssessmentRepository _riskAssessments;
    private readonly IUnitOfWork _uow;
    private readonly IAuditLogService _auditLog;

    public SetInvestmentProjectRiskAssessmentCommandHandler(
        IInvestmentProjectRepository projects,
        IInvestmentRiskAssessmentRepository riskAssessments,
        IUnitOfWork uow,
        IAuditLogService auditLog)
    {
        _projects = projects;
        _riskAssessments = riskAssessments;
        _uow = uow;
        _auditLog = auditLog;
    }

    public async Task Handle(SetInvestmentProjectRiskAssessmentCommand request, CancellationToken ct)
    {
        var project = await _projects.GetByIdAsync(request.InvestmentProjectId, ct)
            ?? throw new NotFoundException($"Investment project {request.InvestmentProjectId} was not found.");

        var assessment = await _riskAssessments.GetByProjectIdAsync(request.InvestmentProjectId, ct);
        var isNew = assessment is null;
        var before = assessment is null ? null : Snapshot(assessment);

        if (isNew)
        {
            assessment = InvestmentRiskAssessment.Create(
                request.InvestmentProjectId,
                request.RiskLevel,
                request.MarketRisk,
                request.LiquidityRisk,
                request.ProjectRisk,
                request.FinancingRisk,
                request.DeveloperRisk,
                request.RiskScore,
                request.RiskSummary);

            _riskAssessments.Add(assessment);
        }
        else
        {
            assessment!.Update(
                request.RiskLevel,
                request.MarketRisk,
                request.LiquidityRisk,
                request.ProjectRisk,
                request.FinancingRisk,
                request.DeveloperRisk,
                request.RiskScore,
                request.RiskSummary);
        }

        // Keep the project's denormalized filter field in sync (Phase 1 spec §32).
        project.SetOverallRiskLevel(request.RiskLevel);

        await _uow.SaveChangesAsync(ct);

        // Audit INV-06: the risk level shown to investors changed; keep who and from what to what.
        await _auditLog.LogAsync(
            request.PerformedByUserId,
            AuditActions.InvestmentRiskChangedByAdmin,
            request.IpAddress,
            oldValue: before,
            newValue: Snapshot(assessment!),
            ct);
    }

    private static string Snapshot(InvestmentRiskAssessment r) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            projectId = r.InvestmentProjectId,
            riskLevel = r.RiskLevel.ToString(),
            marketRisk = r.MarketRisk.ToString(),
            liquidityRisk = r.LiquidityRisk.ToString(),
            projectRisk = r.ProjectRisk.ToString(),
            financingRisk = r.FinancingRisk.ToString(),
            developerRisk = r.DeveloperRisk.ToString(),
            r.RiskScore,
        });
}
