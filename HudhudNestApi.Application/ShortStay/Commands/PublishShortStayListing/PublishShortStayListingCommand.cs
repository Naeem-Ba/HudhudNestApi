using MediatR;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.ShortStay.Interfaces;

namespace HudhudNestApi.Application.ShortStay.Commands.PublishShortStayListing;

public sealed record PublishShortStayListingCommand(Guid ListingId, Guid OwnerId) : IRequest<bool>;

public sealed class PublishShortStayListingCommandHandler : IRequestHandler<PublishShortStayListingCommand, bool>
{
    private readonly IShortStayListingRepository _listings;
    private readonly IUnitOfWork _uow;
    private readonly IModerationCaseService? _cases;

    public PublishShortStayListingCommandHandler(IShortStayListingRepository listings, IUnitOfWork uow, IModerationCaseService? cases = null)
    {
        _cases = cases;
        _listings = listings;
        _uow = uow;
    }

    public async Task<bool> Handle(PublishShortStayListingCommand request, CancellationToken ct)
    {
        var listing = await _listings.GetByIdWithDetailsAsync(request.ListingId, ct)
            ?? throw new NotFoundException($"Listing {request.ListingId} was not found.");

        if (listing.OwnerId != request.OwnerId)
            throw new ForbiddenException("Only the listing owner can publish it.");

        listing.Publish();
        _listings.Update(listing);
        await _uow.SaveChangesAsync(ct);
        if (_cases is not null)
            await _cases.EvaluateAsync(new(AdministrativeResourceType.ShortStay, listing.Id), "PUBLISHED", ct);
        return true;
    }
}

public sealed record UnpublishShortStayListingCommand(Guid ListingId, Guid OwnerId) : IRequest<bool>;

public sealed class UnpublishShortStayListingCommandHandler : IRequestHandler<UnpublishShortStayListingCommand, bool>
{
    private readonly IShortStayListingRepository _listings;
    private readonly IUnitOfWork _uow;
    private readonly IAdministrativeRestrictionService? _restrictions;

    public UnpublishShortStayListingCommandHandler(
        IShortStayListingRepository listings, IUnitOfWork uow, IAdministrativeRestrictionService? restrictions = null)
    {
        _restrictions = restrictions;
        _listings = listings;
        _uow = uow;
    }

    public async Task<bool> Handle(UnpublishShortStayListingCommand request, CancellationToken ct)
    {
        var listing = await _listings.GetByIdWithDetailsAsync(request.ListingId, ct)
            ?? throw new NotFoundException($"Listing {request.ListingId} was not found.");

        if (listing.OwnerId != request.OwnerId)
            throw new ForbiddenException("Only the listing owner can unpublish it.");

        // See UnpublishPropertyCommandHandler: remembered, so lifting a restriction does not publish it again.
        if (listing.IsTakenDown && _restrictions is not null)
            await _restrictions.OwnerHidAsync(new(AdministrativeResourceType.ShortStay, listing.Id), ct);
        listing.Unpublish();
        _listings.Update(listing);
        await _uow.SaveChangesAsync(ct);
        return true;
    }
}
