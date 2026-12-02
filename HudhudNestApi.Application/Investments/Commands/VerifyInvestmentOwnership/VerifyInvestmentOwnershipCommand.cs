using MediatR;

namespace HudhudNestApi.Application.Investments.Commands.VerifyInvestmentOwnership;

/// <summary>An administrator confirms, outside the platform, that the offering office owns or is authorised to offer
/// the property. The platform records the decision; it does not judge the evidence.</summary>
public sealed record VerifyInvestmentOwnershipCommand(
    Guid Id,
    Guid AdministratorUserId,
    string? Note,
    string? IpAddress = null) : IRequest;
