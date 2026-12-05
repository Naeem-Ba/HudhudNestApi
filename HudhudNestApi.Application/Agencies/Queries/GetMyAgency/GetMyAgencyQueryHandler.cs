using MediatR;
using HudhudNestApi.Application.Common;
using HudhudNestApi.Application.Agencies.Directory;
using HudhudNestApi.Application.Agencies.DTOs;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Agencies.Mapping;

namespace HudhudNestApi.Application.Agencies.Queries.GetMyAgency;

/// <summary>
/// Resolves the caller's own agency. Unlike the public page this returns an inactive
/// agency too — its owner is exactly who needs to see that it is switched off.
/// </summary>
public sealed class GetMyAgencyQueryHandler
    : IRequestHandler<GetMyAgencyQuery, AgencyDto?>
{
    private readonly IAgencyRepository _agencies;
    private readonly IAgencyDirectoryReader _directory;

    public GetMyAgencyQueryHandler(IAgencyRepository agencies, IAgencyDirectoryReader directory)
    {
        _agencies = agencies;
        _directory = directory;
    }

    public async Task<AgencyDto?> Handle(
        GetMyAgencyQuery request,
        CancellationToken cancellationToken)
    {
        var account = await _agencies.GetUserAccountAsync(request.RequestingUserId, cancellationToken);

        if (account?.AgencyId is null)
            return null;

        var agency = await _agencies.GetByIdAsync(account.AgencyId.Value, cancellationToken);

        if (agency is null || agency.IsDeleted)
            return null;

        var members = await _agencies.GetMembersAsync(agency.Id, cancellationToken);

        var dto = AgencyMapper.ToDto(agency, members, members.Count) with
        {
            Branches = await _directory.GetBranchesAsync(agency.Id, cancellationToken),
            IsFoundingOffice = await _directory.IsFoundingOfficeAsync(agency.Id, cancellationToken),
        };

        // The owner is a member of the agency; fall back to a lookup only if the list lacks them.
        var owner = members.FirstOrDefault(member => member.Id == agency.OwnerUserId)
            ?? await _agencies.GetUserAccountAsync(agency.OwnerUserId, cancellationToken);

        if (owner is null)
            return dto;

        return dto with
        {
            OwnerPlanStatus = owner.GetEffectivePlanStatus(DateTime.UtcNow).ToString(),
            OwnerPlanExpiresAt = owner.PlanExpiresAt.AsUtc()
        };
    }
}
