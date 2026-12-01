using MediatR;
using HudhudNestApi.Application.Investments.Commands.UpdateInvestmentProject;
using HudhudNestApi.Application.Investments.Services;
using HudhudNestApi.Domain.Investments.Enums;

namespace HudhudNestApi.Application.Investments.AgencyOffice;

/// <summary>The office's editable fields. There is no raised amount here: progress is the administrator's to record.</summary>
public sealed record UpdateAgencyInvestmentCommand(
    Guid UserId,
    Guid ProjectId,
    string Title,
    string? ShortDescription,
    string Description,
    InvestmentProjectType ProjectType,
    decimal TargetAmount,
    decimal MinimumInvestment,
    decimal? MaximumInvestment,
    string Currency,
    int InvestmentTermMonths,
    decimal ExpectedReturnMin,
    decimal ExpectedReturnMax,
    DateOnly? StartDate,
    DateOnly? EndDate) : IRequest;

public sealed class UpdateAgencyInvestmentCommandHandler : IRequestHandler<UpdateAgencyInvestmentCommand>
{
    private readonly AgencyInvestmentAccess _access;
    private readonly ISender _sender;

    public UpdateAgencyInvestmentCommandHandler(AgencyInvestmentAccess access, ISender sender)
    {
        _access = access;
        _sender = sender;
    }

    public async Task Handle(UpdateAgencyInvestmentCommand request, CancellationToken ct)
    {
        var actor = await _access.ResolveAsync(request.UserId, requireOwner: false, ct);
        var project = await _access.LoadEditableProjectAsync(actor, request.ProjectId, ct);

        await _sender.Send(
            new UpdateInvestmentProjectCommand(
                project.Id, request.Title, request.ShortDescription, request.Description, request.ProjectType,
                request.TargetAmount, request.MinimumInvestment, request.MaximumInvestment, request.Currency,
                request.InvestmentTermMonths, request.ExpectedReturnMin, request.ExpectedReturnMax,
                request.StartDate, request.EndDate, project.RaisedAmount),
            ct);
    }
}
