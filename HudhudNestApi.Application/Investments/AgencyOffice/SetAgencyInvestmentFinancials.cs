using MediatR;
using HudhudNestApi.Application.Investments.Commands.SetInvestmentProjectFinancials;
using HudhudNestApi.Application.Investments.Services;

namespace HudhudNestApi.Application.Investments.AgencyOffice;

public sealed record SetAgencyInvestmentFinancialsCommand(
    Guid UserId,
    Guid ProjectId,
    decimal PurchasePrice,
    decimal RenovationCost,
    decimal ConstructionCost,
    decimal Taxes,
    decimal NotaryCost,
    decimal BrokerCost,
    decimal FinancingCost,
    decimal OperatingCost,
    decimal ContingencyReserve,
    decimal ExpectedRevenue,
    decimal ExpectedProfit) : IRequest;

public sealed class SetAgencyInvestmentFinancialsCommandHandler : IRequestHandler<SetAgencyInvestmentFinancialsCommand>
{
    private readonly AgencyInvestmentAccess _access;
    private readonly ISender _sender;

    public SetAgencyInvestmentFinancialsCommandHandler(AgencyInvestmentAccess access, ISender sender)
    {
        _access = access;
        _sender = sender;
    }

    public async Task Handle(SetAgencyInvestmentFinancialsCommand request, CancellationToken ct)
    {
        var actor = await _access.ResolveAsync(request.UserId, requireOwner: false, ct);
        var project = await _access.LoadEditableProjectAsync(actor, request.ProjectId, ct);

        await _sender.Send(
            new SetInvestmentProjectFinancialsCommand(
                project.Id, request.PurchasePrice, request.RenovationCost, request.ConstructionCost, request.Taxes,
                request.NotaryCost, request.BrokerCost, request.FinancingCost, request.OperatingCost,
                request.ContingencyReserve, request.ExpectedRevenue, request.ExpectedProfit),
            ct);
    }
}
