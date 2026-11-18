using System.Text.Json;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Commands.UpdateProperty;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Domain.Audit.Constants;
using MediatR;

namespace HudhudNestApi.Application.Listings.Commands.ChangePropertyStatus;

/// <summary>
/// Who may change a listing's status, then the change itself through <see cref="UpdatePropertyCommand"/>
/// so the status rules live in one place.
///
/// Allowed: the listing's publisher, and the owner of the office the listing is attributed to while the
/// publisher is still a member of that office (so an office manager can mark an agent's listing Sold when
/// the agent is away). Only the status: every other field stays the publisher's alone. An agent who left
/// the office keeps sole control of their listings even though AgencyId stays on them.
/// </summary>
public sealed class ChangePropertyStatusCommandHandler
    : IRequestHandler<ChangePropertyStatusCommand, ChangePropertyStatusResult>
{
    private readonly IPropertyRepository _properties;
    private readonly IAgencyRepository _agencies;
    private readonly ISender _sender;
    private readonly IAuditLogService _audit;

    public ChangePropertyStatusCommandHandler(
        IPropertyRepository properties,
        IAgencyRepository agencies,
        ISender sender,
        IAuditLogService audit)
    {
        _properties = properties;
        _agencies = agencies;
        _sender = sender;
        _audit = audit;
    }

    public async Task<ChangePropertyStatusResult> Handle(ChangePropertyStatusCommand request, CancellationToken ct)
    {
        var property = await _properties.GetByIdAsync(request.PropertyId, ct);
        if (property is null || property.IsDeleted)
            throw new NotFoundException("Property was not found.");

        var byAgencyOwner = property.OwnerId != request.RequestingUserId;
        if (byAgencyOwner && !await IsOwnerOfPublishersOfficeAsync(property.AgencyId, property.OwnerId, request.RequestingUserId, ct))
            throw new ForbiddenException("Only the listing's publisher or the owner of its office can change its status.");

        var oldStatus = property.Status;

        // Acts as the publisher: the quota that a reopened listing takes again is the publisher's (or
        // their office's), and the change notification goes to the publisher, which is how an agent
        // learns that the office owner moved their listing.
        await _sender.Send(UpdatePropertyCommand.StatusOnly(property.Id, property.OwnerId, request.Status), ct);

        if (byAgencyOwner && oldStatus != request.Status)
        {
            await _audit.LogAsync(
                request.RequestingUserId,
                AuditActions.ListingStatusChangedByAgencyOwner,
                request.IpAddress,
                oldValue: JsonSerializer.Serialize(new { propertyId = property.Id, publisherId = property.OwnerId, status = oldStatus.ToString() }),
                newValue: JsonSerializer.Serialize(new { propertyId = property.Id, publisherId = property.OwnerId, status = request.Status.ToString() }),
                ct);
        }

        return new ChangePropertyStatusResult(property.Id, request.Status, byAgencyOwner);
    }

    private async Task<bool> IsOwnerOfPublishersOfficeAsync(Guid? agencyId, Guid publisherId, Guid userId, CancellationToken ct)
    {
        if (agencyId is not { } id)
            return false;

        var agency = await _agencies.GetByIdAsync(id, ct);
        if (agency is null || agency.OwnerUserId != userId)
            return false;

        var publisher = await _agencies.GetUserAccountAsync(publisherId, ct);
        return publisher?.AgencyId == id;
    }
}
