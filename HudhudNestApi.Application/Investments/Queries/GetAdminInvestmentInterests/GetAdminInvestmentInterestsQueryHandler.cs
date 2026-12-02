using MediatR;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Investments.DTOs;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Domain.Audit.Constants;

namespace HudhudNestApi.Application.Investments.Queries.GetAdminInvestmentInterests;

public sealed class GetAdminInvestmentInterestsQueryHandler
    : IRequestHandler<GetAdminInvestmentInterestsQuery, IReadOnlyList<AdminInvestmentInterestDto>>
{
    private readonly IInvestmentProjectRepository _projects;
    private readonly IInvestmentInterestRepository _interests;
    private readonly IAuditLogService _auditLog;

    public GetAdminInvestmentInterestsQueryHandler(
        IInvestmentProjectRepository projects, IInvestmentInterestRepository interests, IAuditLogService auditLog)
    {
        _projects = projects;
        _interests = interests;
        _auditLog = auditLog;
    }

    public async Task<IReadOnlyList<AdminInvestmentInterestDto>> Handle(
        GetAdminInvestmentInterestsQuery request, CancellationToken ct)
    {
        _ = await _projects.GetByIdAsync(request.InvestmentProjectId, ct)
            ?? throw new NotFoundException($"Investment project {request.InvestmentProjectId} was not found.");

        var interests = await _interests.GetForProjectAsync(request.InvestmentProjectId, ct);

        // Audit INV-07: the list carries investors' contact details, so each read by staff leaves a row
        // (who, which project, how many people); the details themselves are never copied into the log.
        await _auditLog.LogAsync(
            request.PerformedByUserId,
            AuditActions.InvestmentInterestListViewedByAdmin,
            request.IpAddress,
            oldValue: null,
            newValue: System.Text.Json.JsonSerializer.Serialize(
                new { projectId = request.InvestmentProjectId, count = interests.Count }),
            ct);

        return interests;
    }
}
