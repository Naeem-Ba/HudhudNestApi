using MediatR;
using HudhudNestApi.Application.Agencies.Directory;
using HudhudNestApi.Application.Listings.DTOs;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Application.Listings.Mappers;
using HudhudNestApi.Application.Listings.Views;

namespace HudhudNestApi.Application.Listings.Queries.GetPropertyById;

/// <summary>
/// Public listing detail. Only published, unexpired listings are visible here — the owner's
/// own preview of an unpublished listing goes through GetPropertyForManagementQuery instead.
///
/// This handler used to carry its own internal MapToDto(), which GetPropertiesListQueryHandler
/// also called. That copy fell seven fields behind PropertyMapper.ToDto (structured location
/// and availability freshness), so the two public read paths quietly returned less than the
/// owner-facing ones. It is gone; there is one mapper.
/// </summary>
public sealed class GetPropertyByIdQueryHandler
    : IRequestHandler<GetPropertyByIdQuery, PropertyDto?>
{
    private readonly IPropertyRepository _repo;
    private readonly IListingViewRepository _views;
    private readonly IAgencyDirectoryReader _agencies;
    private readonly HudhudNestApi.Application.Common.Interfaces.IImageDeliveryService _images;

    public GetPropertyByIdQueryHandler(
        IPropertyRepository repo,
        IListingViewRepository views,
        IAgencyDirectoryReader agencies,
        HudhudNestApi.Application.Common.Interfaces.IImageDeliveryService images)
    {
        _repo = repo;
        _views = views;
        _agencies = agencies;
        _images = images;
    }

    public async Task<PropertyDto?> Handle(
        GetPropertyByIdQuery request,
        CancellationToken cancellationToken)
    {
        var property = await _repo.GetPublishedByIdWithDetailsAsync(request.Id, cancellationToken);
        if (property is null)
            return null;

        var dto = PropertyMapper.ToDto(property, includeVideo: true, images: _images);
        await _views.ApplyViewCountsAsync(new[] { dto }, cancellationToken);

        // Office card: one extra command, and only for a listing published under an office.
        if (property.AgencyId is { } agencyId
            && await _agencies.GetListingBadgeAsync(agencyId, cancellationToken) is { } office)
        {
            dto.AgencyName = office.Name;
            dto.AgencySlug = office.Slug;
            dto.AgencyLogoUrl = office.LogoUrl;
            dto.AgencyIsVerified = office.IsVerified;
            dto.AgencyIsFoundingOffice = office.IsFoundingOffice;
            dto.AgencyRatingAverage = office.RatingAverage;
            dto.AgencyRatingCount = office.RatingCount;

            // A removed branch is no longer among the office's branches: the listing then simply shows none.
            if (property.AgencyBranchId is { } branchId)
            {
                var branch = (await _agencies.GetBranchesAsync(agencyId, cancellationToken)).FirstOrDefault(b => b.Id == branchId);
                dto.AgencyBranchName = branch?.Name;
                dto.AgencyBranchAddress = branch?.Address;
                if (branch is null) dto.AgencyBranchId = null;
            }
        }

        return dto;
    }
}
