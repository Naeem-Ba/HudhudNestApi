using MediatR;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Investments.DTOs;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Application.Investments.Services;

namespace HudhudNestApi.Application.Investments.AgencyOffice;

public sealed record GetAgencyInvestmentQuery(Guid UserId, Guid ProjectId) : IRequest<AgencyInvestmentDetailsDto>;

public sealed class GetAgencyInvestmentQueryHandler : IRequestHandler<GetAgencyInvestmentQuery, AgencyInvestmentDetailsDto>
{
    private readonly AgencyInvestmentAccess _access;
    private readonly IInvestmentProjectRepository _projects;
    private readonly IInvestmentProjectFinancialsRepository _financials;
    private readonly IInvestmentDocumentRepository _documents;
    private readonly IMediaStorageService _storage;

    public GetAgencyInvestmentQueryHandler(
        AgencyInvestmentAccess access,
        IInvestmentProjectRepository projects,
        IInvestmentProjectFinancialsRepository financials,
        IInvestmentDocumentRepository documents,
        IMediaStorageService storage)
    {
        _access = access;
        _projects = projects;
        _financials = financials;
        _documents = documents;
        _storage = storage;
    }

    public async Task<AgencyInvestmentDetailsDto> Handle(GetAgencyInvestmentQuery request, CancellationToken ct)
    {
        var actor = await _access.ResolveAsync(request.UserId, requireOwner: false, ct);
        var project = await _access.LoadProjectAsync(actor, request.ProjectId, ct);

        var details = await _projects.GetDetailsForAdminAsync(project.Id, ct)
            ?? throw new NotFoundException($"Investment project {request.ProjectId} was not found.");
        var financials = await _financials.GetSummaryForStaffAsync(project.Id, ct);

        var documents = await _documents.GetAllDocumentsForAdminAsync(project.Id, ct);
        var hasOwnershipDocument = await _documents.HasOwnershipDocumentAsync(project.Id, ct);
        documents = await InvestmentDocumentLinks.WithSignedPrivateLinksAsync(documents, project.Id, _documents, _storage, ct);

        var canEdit = AgencyInvestmentAccess.CanEdit(project);
        return new AgencyInvestmentDetailsDto(
            details,
            project.RejectionReason,
            project.IsOwnershipVerified,
            canEdit,
            financials,
            documents,
            AgencyInvestmentReadiness.Compute(actor, project, financials is not null, hasOwnershipDocument));
    }
}
