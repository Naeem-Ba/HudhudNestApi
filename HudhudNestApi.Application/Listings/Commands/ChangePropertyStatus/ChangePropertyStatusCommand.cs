using HudhudNestApi.Domain.Enums;
using MediatR;

namespace HudhudNestApi.Application.Listings.Commands.ChangePropertyStatus;

/// <summary>
/// PATCH /api/properties/{id}/status: the listing's publisher, or the owner of the office the listing is
/// attributed to, moves it to another status (Reserved, back to Available, Sold, Rented, Archived).
/// </summary>
public sealed record ChangePropertyStatusCommand(
    Guid PropertyId,
    Guid RequestingUserId,
    PropertyStatus Status,
    string? IpAddress = null) : IRequest<ChangePropertyStatusResult>;

/// <param name="ChangedByAgencyOwner">True when the office owner acted on an agent's listing.</param>
public sealed record ChangePropertyStatusResult(Guid PropertyId, PropertyStatus Status, bool ChangedByAgencyOwner);
