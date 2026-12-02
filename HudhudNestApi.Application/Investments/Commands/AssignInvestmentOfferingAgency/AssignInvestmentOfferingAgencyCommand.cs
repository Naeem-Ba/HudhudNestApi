using MediatR;

namespace HudhudNestApi.Application.Investments.Commands.AssignInvestmentOfferingAgency;

/// <summary>Names or changes the offering office of a project that is still editable (Draft or returned).</summary>
public sealed record AssignInvestmentOfferingAgencyCommand(Guid Id, Guid AgencyId) : IRequest;
