using MediatR;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Investments.Commands.SubmitInvestmentProjectForReview;
using HudhudNestApi.Application.Investments.Interfaces;
using HudhudNestApi.Application.Investments.Services;
using HudhudNestApi.Domain.Audit.Constants;

namespace HudhudNestApi.Application.Investments.AgencyOffice;

public sealed record SubmitAgencyInvestmentCommand(Guid UserId, Guid ProjectId, string? IpAddress) : IRequest;

/// <summary>Only the office's owner sends a project to the administrators, and only an administratively verified
/// office can. The project must carry what the reviewer needs: a description, financials and an ownership document.</summary>
public sealed class SubmitAgencyInvestmentCommandHandler : IRequestHandler<SubmitAgencyInvestmentCommand>
{
    private readonly AgencyInvestmentAccess _access;
    private readonly IInvestmentProjectFinancialsRepository _financials;
    private readonly IInvestmentDocumentRepository _documents;
    private readonly ISender _sender;
    private readonly IAuditLogService _audit;

    public SubmitAgencyInvestmentCommandHandler(
        AgencyInvestmentAccess access,
        IInvestmentProjectFinancialsRepository financials,
        IInvestmentDocumentRepository documents,
        ISender sender,
        IAuditLogService audit)
    {
        _access = access;
        _financials = financials;
        _documents = documents;
        _sender = sender;
        _audit = audit;
    }

    public async Task Handle(SubmitAgencyInvestmentCommand request, CancellationToken ct)
    {
        var actor = await _access.ResolveAsync(request.UserId, requireOwner: true, ct);
        var project = await _access.LoadEditableProjectAsync(actor, request.ProjectId, ct);

        if (!AgencyInvestmentAccess.IsVerified(actor.Agency))
            throw new ConflictException("مكتبكم غير موثّق إداريًا بعد؛ لا يمكن إرسال مشروع للمراجعة قبل توثيقه.");

        if (string.IsNullOrWhiteSpace(project.Title) || string.IsNullOrWhiteSpace(project.Description))
            throw new ConflictException("أكمل عنوان المشروع ووصفه قبل الإرسال.");

        if (await _financials.GetByProjectIdAsync(project.Id, ct) is null)
            throw new ConflictException("أدخل البيانات المالية للمشروع قبل الإرسال.");

        if (!await _documents.HasOwnershipDocumentAsync(project.Id, ct))
            throw new ConflictException("أرفق مستند ملكية العقار أو تفويض المالك للمكتب قبل الإرسال.");

        await _sender.Send(new SubmitInvestmentProjectForReviewCommand(project.Id), ct);

        await _audit.LogAsync(
            request.UserId,
            AuditActions.InvestmentSubmittedByOffice,
            request.IpAddress,
            oldValue: null,
            newValue: System.Text.Json.JsonSerializer.Serialize(new { projectId = project.Id, agencyId = actor.Agency.Id }),
            ct);
    }
}
