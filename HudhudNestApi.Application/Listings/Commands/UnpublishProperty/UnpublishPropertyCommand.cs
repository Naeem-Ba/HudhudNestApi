using MediatR;

namespace HudhudNestApi.Application.Listings.Commands.UnpublishProperty;

/// <summary>
/// Hides a listing from the public site without deleting it (QA Phase 8, P8-D06a). The
/// owner (or an administrator) brings it back through the existing publish command, which
/// keeps checking the image requirement and refuses expired or taken-down listings.
/// </summary>
public sealed record UnpublishPropertyCommand(
    Guid PropertyId,
    Guid RequestingUserId,
    bool IsAdmin) : IRequest;
