using MediatR;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Application.Investments.Services;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Investments.Enums;

namespace HudhudNestApi.Application.Investments.Commands.PublishInvestmentProject;

/// <summary>
/// Publishes a Scheduled project — but only once every cross-aggregate readiness rule from
/// Phase 1 spec §17 is satisfied. The InvestmentProject aggregate cannot see its sibling
/// aggregates (financials/risk/documents), so these checks live here rather than inside
/// InvestmentProject.Publish().
/// </summary>
public sealed class PublishInvestmentProjectCommandHandler : IRequestHandler<PublishInvestmentProjectCommand>
{
    /// <summary>
    /// Explicitly-coded minimum document set a project must have publicly attached before it can
    /// go live — Phase 1 spec §17 requires this be defined in code, not just a comment.
    /// </summary>
    public static readonly IReadOnlyCollection<InvestmentDocumentType> RequiredPublicDocumentTypes =
        [InvestmentDocumentType.ProjectPlan, InvestmentDocumentType.FinancialStatement];

    private readonly IInvestmentProjectRepository _projects;
    private readonly IInvestmentProjectFinancialsRepository _financials;
    private readonly IInvestmentRiskAssessmentRepository _risk;
    private readonly IInvestmentDocumentRepository _documents;
    private readonly IAgencyRepository _agencies;
    private readonly IUnitOfWork _uow;
    private readonly InvestmentOfficeNotifier _officeNotifier;

    public PublishInvestmentProjectCommandHandler(
        IInvestmentProjectRepository projects,
        IInvestmentProjectFinancialsRepository financials,
        IInvestmentRiskAssessmentRepository risk,
        IInvestmentDocumentRepository documents,
        IAgencyRepository agencies,
        IUnitOfWork uow,
        InvestmentOfficeNotifier officeNotifier)
    {
        _projects = projects;
        _financials = financials;
        _risk = risk;
        _documents = documents;
        _agencies = agencies;
        _uow = uow;
        _officeNotifier = officeNotifier;
    }

    public async Task Handle(PublishInvestmentProjectCommand request, CancellationToken ct)
    {
        var project = await _projects.GetByIdAsync(request.Id, ct)
            ?? throw new NotFoundException($"Investment project {request.Id} was not found.");

        InvestmentOfferingGate.EnsureActorIsNotCreator(project, request.ActorUserId, "نشر");
        await InvestmentOfferingGate.EnsureOfficeStillVerifiedAsync(project, _agencies, ct);

        var missing = new List<string>();

        if (string.IsNullOrWhiteSpace(project.Title) || string.IsNullOrWhiteSpace(project.Description))
            missing.Add("عنوان أو وصف المشروع");

        var financials = await _financials.GetByProjectIdAsync(project.Id, ct);
        if (financials is null)
            missing.Add("البيانات المالية للمشروع");

        var riskAssessment = await _risk.GetByProjectIdAsync(project.Id, ct);
        if (riskAssessment is null)
            missing.Add("تقييم المخاطر");

        // Deliberately NOT GetPublicDocumentsAsync: that repository method additionally requires
        // the parent project's Status to already be Published (Phase 1 §20 gate) — but at this
        // point in the workflow the project is still Scheduled, one step away from becoming
        // Published. Using it here made every publish attempt fail the document-readiness check
        // even with the exact required documents correctly attached and public (caught by a real
        // HTTP integration test in Phase 2 — the Application-layer unit test for this handler
        // mocks IInvestmentDocumentRepository directly, so it never exercised the real gate).
        var allDocuments = await _documents.GetAllDocumentsForAdminAsync(project.Id, ct);
        var publicDocumentTypes = allDocuments.Where(d => d.IsPublic).Select(d => d.DocumentType).ToHashSet();
        var missingDocumentTypes = RequiredPublicDocumentTypes
            .Where(required => !publicDocumentTypes.Contains(required))
            .ToList();
        if (missingDocumentTypes.Count > 0)
            missing.Add($"المستندات المطلوبة ({string.Join(", ", missingDocumentTypes)})");

        if (missing.Count > 0)
        {
            throw new DomainException(
                $"لا يمكن نشر المشروع — العناصر التالية ناقصة: {string.Join(" | ", missing)}.");
        }

        // QA Phase 25 (P25-D07): publishing an Approved project goes straight through. Scheduling with no date was
        // a separate manual step whose only effect was to say "publish later"; asking to publish now already says so.
        // Done after the readiness checks, so a project that is not ready stays Approved.
        if (project.Status == InvestmentProjectStatus.Approved)
            project.Schedule(null);

        project.Publish();
        await _uow.SaveChangesAsync(ct);

        await _officeNotifier.NotifyPublishedAsync(project, ct);
    }
}
