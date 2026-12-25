using MediatR;
using HudhudNestApi.Application.Agencies.Directory;
using HudhudNestApi.Application.Agencies.DTOs;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Agencies.Mapping;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Common.Exceptions;

namespace HudhudNestApi.Application.Agencies.Queries.GetAgencyBySlug;

/// <summary>
/// Resolves the public agency page.
///
/// An inactive agency is reported as not found rather than as "deactivated": this endpoint
/// is anonymous, and confirming that a slug exists but is switched off tells an unauthenticated
/// caller more about the account than they need. The owner sees the real state through
/// GetMyAgency, which is authenticated.
/// </summary>
public sealed class GetAgencyBySlugQueryHandler
    : IRequestHandler<GetAgencyBySlugQuery, AgencyDto>
{
    private readonly IAgencyRepository _agencies;
    private readonly IAgencyDirectoryReader _directory;
    private readonly IAgencyStandingPolicy? _standing;

    public GetAgencyBySlugQueryHandler(IAgencyRepository agencies, IAgencyDirectoryReader directory, IAgencyStandingPolicy? standing = null)
    {
        _standing = standing;
        _agencies = agencies;
        _directory = directory;
    }

    public async Task<AgencyDto> Handle(
        GetAgencyBySlugQuery request,
        CancellationToken cancellationToken)
    {
        Agency? agency;

        try
        {
            // RELEASE-BLOCKERS-AR.md B-12: NormalizeSlug throws DomainException for a
            // malformed slug (e.g. "---"), which the exception middleware maps to 400 — while
            // a well-formed slug that simply does not exist answers 404 below. That
            // difference is itself a signal to an unauthenticated caller, and contradicts
            // this handler's own stated intent of revealing nothing about a slug's validity.
            // A malformed slug IS an unknown slug; both answer the same way now.
            var slug = Agency.NormalizeSlug(request.Slug);
            agency = await _agencies.GetBySlugAsync(slug, cancellationToken);
        }
        catch (DomainException)
        {
            throw new NotFoundException("Agency was not found.");
        }

        if (agency is null || agency.IsDeleted || !agency.IsActive)
            throw new NotFoundException("Agency was not found.");

        // The same answer while administration has not approved the office, or has suspended it.
        if (_standing is not null && !await _standing.IsPubliclyVisibleAsync(agency.Id, cancellationToken))
            throw new NotFoundException("Agency was not found.");

        var members = await _agencies.GetMembersAsync(agency.Id, cancellationToken);

        // Interim mitigation for B-2 (RELEASE-BLOCKERS-AR.md): AddAgencyMemberCommandHandler
        // lets an owner attach any user id it knows with no consent step at all — no
        // invitation, no acceptance, nothing. That gap is not closed here (fixing it for real
        // needs an invitation entity and an accept/decline flow, deliberately deferred as a
        // product decision). What this closes is the part that is otherwise irreversible the
        // moment it happens: publishing a real person's name and photo on this anonymous page
        // before they ever agreed to be associated with the agency. The owner's own consent is
        // implicit in owning the agency, so only the owner is shown here. Every other member is
        // still a real member operationally — GetMyAgencyQueryHandler still shows the owner
        // their full roster — they are just not published publicly yet.
        var publicMembers = members
            .Where(member => member.Id == agency.OwnerUserId)
            .ToList();

        var listingCounts = await _directory.GetListingCountsAsync(agency.Id, cancellationToken);

        var branches = await _directory.GetBranchesAsync(agency.Id, cancellationToken);

        // Privacy hardening (SEO/AI audit S-10, 2026-12-15): this endpoint is anonymous and cached, so
        // it must not carry the unverified licence number (it is typed freely by the office and was
        // seen holding a phone number) nor a member's legal full name. Both stay available through
        // the authenticated owner/admin views (GetMyAgency, admin lists), which do not use this handler.
        // ContactEmail/ContactPhone stay: they are the office's deliberately published contact channel.
        var dto = AgencyMapper.ToDto(agency, publicMembers, members.Count, listingCounts);
        return dto with
        {
            LicenseNumber = null,
            Members = publicMembers
                .Select(member => AgencyMapper.ToMemberDto(member, agency.OwnerUserId) with
                {
                    DisplayName = member.GetPublicName(),
                })
                .ToList(),
            Branches = branches,
            IsFoundingOffice = await _directory.IsFoundingOfficeAsync(agency.Id, cancellationToken),
        };
    }
}
