using HudhudNestApi.Application.Investments.DTOs;
using HudhudNestApi.Application.Investments.Services;
using HudhudNestApi.Domain.Investments.Entities;

namespace HudhudNestApi.Application.Investments.AgencyOffice;

internal static class AgencyInvestmentReadiness
{
    public static AgencyInvestmentReadinessDto Compute(
        AgencyActor actor, InvestmentProject project, bool hasFinancials, bool hasOwnershipDocument)
    {
        var hasTitleAndDescription = !string.IsNullOrWhiteSpace(project.Title) && !string.IsNullOrWhiteSpace(project.Description);
        var officeVerified = AgencyInvestmentAccess.IsVerified(actor.Agency);
        var canSubmit = AgencyInvestmentAccess.CanEdit(project)
            && hasTitleAndDescription && hasFinancials && hasOwnershipDocument && officeVerified && actor.IsOwner;
        return new AgencyInvestmentReadinessDto(
            hasTitleAndDescription, hasFinancials, hasOwnershipDocument, officeVerified, actor.IsOwner, canSubmit);
    }
}
