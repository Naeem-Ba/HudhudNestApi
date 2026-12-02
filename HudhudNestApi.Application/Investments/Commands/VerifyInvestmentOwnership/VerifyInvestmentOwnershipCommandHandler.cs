using MediatR;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Application.Investments.Services;
using HudhudNestApi.Domain.Audit.Constants;

namespace HudhudNestApi.Application.Investments.Commands.VerifyInvestmentOwnership;

public sealed class VerifyInvestmentOwnershipCommandHandler : IRequestHandler<VerifyInvestmentOwnershipCommand>
{
    private readonly IInvestmentProjectRepository _projects;
    private readonly IInvestmentDocumentRepository _documents;
    private readonly IUnitOfWork _uow;
    private readonly IAuditLogService _auditLog;

    public VerifyInvestmentOwnershipCommandHandler(
        IInvestmentProjectRepository projects, IInvestmentDocumentRepository documents, IUnitOfWork uow, IAuditLogService auditLog)
    {
        _projects = projects;
        _documents = documents;
        _uow = uow;
        _auditLog = auditLog;
    }

    public async Task Handle(VerifyInvestmentOwnershipCommand request, CancellationToken ct)
    {
        var project = await _projects.GetByIdAsync(request.Id, ct)
            ?? throw new NotFoundException($"Investment project {request.Id} was not found.");

        InvestmentOfferingGate.EnsureActorIsNotCreator(project, request.AdministratorUserId, "توثيق ملكية");

        // The administrator verifies a document, not a claim: there must be one to look at.
        if (!await _documents.HasOwnershipDocumentAsync(project.Id, ct))
            throw new ConflictException("أرفق مستند الملكية أو التفويض قبل توثيق الملكية.");

        project.VerifyOwnership(request.AdministratorUserId, request.Note);
        await _uow.SaveChangesAsync(ct);

        await _auditLog.LogAsync(
            request.AdministratorUserId,
            AuditActions.InvestmentOwnershipVerifiedByAdmin,
            request.IpAddress,
            oldValue: null,
            newValue: System.Text.Json.JsonSerializer.Serialize(
                new { projectId = project.Id, offeringAgencyId = project.OfferingAgencyId }),
            ct);
    }
}
