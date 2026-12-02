using MediatR;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Investments.Commands.CreateInvestmentProject;
using HudhudNestApi.Application.Investments.Services;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Investments.Enums;

namespace HudhudNestApi.Application.Investments.AgencyOffice;

public sealed record CreateAgencyInvestmentCommand(
    Guid UserId,
    Guid PropertyId,
    string Title,
    string Description,
    InvestmentProjectType ProjectType,
    string Currency,
    string? IpAddress) : IRequest<Guid>;

/// <summary>An office opens a draft on a property that belongs to it (<c>Property.AgencyId</c>). The rules of the
/// administrator's create (taken-down property, one open project per property, validation) are reused as they are.</summary>
public sealed class CreateAgencyInvestmentCommandHandler : IRequestHandler<CreateAgencyInvestmentCommand, Guid>
{
    private readonly AgencyInvestmentAccess _access;
    private readonly IPropertyReadRepository _properties;
    private readonly ISender _sender;
    private readonly IAuditLogService _audit;

    public CreateAgencyInvestmentCommandHandler(
        AgencyInvestmentAccess access, IPropertyReadRepository properties, ISender sender, IAuditLogService audit)
    {
        _access = access;
        _properties = properties;
        _sender = sender;
        _audit = audit;
    }

    public async Task<Guid> Handle(CreateAgencyInvestmentCommand request, CancellationToken ct)
    {
        var actor = await _access.ResolveAsync(request.UserId, requireOwner: false, ct);

        var property = await _properties.GetByIdAsync(request.PropertyId, ct)
            ?? throw new NotFoundException($"Property {request.PropertyId} was not found.");
        if (property.AgencyId != actor.Agency.Id)
            throw new ForbiddenException("هذا العقار لا يتبع مكتبكم.", "INVESTMENT_PROPERTY_NOT_OF_AGENCY");

        var id = await _sender.Send(
            new CreateInvestmentProjectCommand(
                property.Id, request.UserId, request.Title, request.Description,
                request.ProjectType, request.Currency, actor.Agency.Id),
            ct);

        await _audit.LogAsync(
            request.UserId,
            AuditActions.InvestmentProjectCreatedByOffice,
            request.IpAddress,
            oldValue: null,
            newValue: System.Text.Json.JsonSerializer.Serialize(new { projectId = id, agencyId = actor.Agency.Id }),
            ct);

        return id;
    }
}
