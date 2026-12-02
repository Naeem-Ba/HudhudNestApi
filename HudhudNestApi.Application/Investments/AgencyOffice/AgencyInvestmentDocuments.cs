using MediatR;
using HudhudNestApi.Application.Investments.Commands.AddInvestmentDocument;
using HudhudNestApi.Application.Investments.Commands.RemoveInvestmentDocument;
using HudhudNestApi.Application.Investments.DTOs;
using HudhudNestApi.Application.Investments.Services;
using HudhudNestApi.Domain.Investments.Enums;

namespace HudhudNestApi.Application.Investments.AgencyOffice;

/// <summary>An office attaches a document to its own draft. It is never public: whether a document is shown on the
/// public page is the administrator's decision (and an ownership document is never shown at all).</summary>
public sealed record AddAgencyInvestmentDocumentCommand(
    Guid UserId,
    Guid ProjectId,
    InvestmentDocumentType DocumentType,
    InvestmentDocumentUploadFileDto File) : IRequest<Guid>;

public sealed class AddAgencyInvestmentDocumentCommandHandler : IRequestHandler<AddAgencyInvestmentDocumentCommand, Guid>
{
    private readonly AgencyInvestmentAccess _access;
    private readonly ISender _sender;

    public AddAgencyInvestmentDocumentCommandHandler(AgencyInvestmentAccess access, ISender sender)
    {
        _access = access;
        _sender = sender;
    }

    public async Task<Guid> Handle(AddAgencyInvestmentDocumentCommand request, CancellationToken ct)
    {
        var actor = await _access.ResolveAsync(request.UserId, requireOwner: false, ct);
        var project = await _access.LoadEditableProjectAsync(actor, request.ProjectId, ct);

        return await _sender.Send(
            new AddInvestmentDocumentCommand(project.Id, request.DocumentType, request.File, IsPublic: false), ct);
    }
}

public sealed record RemoveAgencyInvestmentDocumentCommand(Guid UserId, Guid ProjectId, Guid DocumentId) : IRequest;

public sealed class RemoveAgencyInvestmentDocumentCommandHandler : IRequestHandler<RemoveAgencyInvestmentDocumentCommand>
{
    private readonly AgencyInvestmentAccess _access;
    private readonly ISender _sender;

    public RemoveAgencyInvestmentDocumentCommandHandler(AgencyInvestmentAccess access, ISender sender)
    {
        _access = access;
        _sender = sender;
    }

    public async Task Handle(RemoveAgencyInvestmentDocumentCommand request, CancellationToken ct)
    {
        var actor = await _access.ResolveAsync(request.UserId, requireOwner: false, ct);
        var project = await _access.LoadEditableProjectAsync(actor, request.ProjectId, ct);

        await _sender.Send(new RemoveInvestmentDocumentCommand(project.Id, request.DocumentId, request.UserId), ct);
    }
}
