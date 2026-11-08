using MediatR;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Interfaces;

namespace HudhudNestApi.Application.Listings.Commands.UnpublishProperty;

public sealed class UnpublishPropertyCommandHandler
    : IRequestHandler<UnpublishPropertyCommand>
{
    private readonly IPropertyRepository _repository;
    private readonly IUnitOfWork _unitOfWork;

    public UnpublishPropertyCommandHandler(
        IPropertyRepository repository,
        IUnitOfWork unitOfWork)
    {
        _repository = repository;
        _unitOfWork = unitOfWork;
    }

    public async Task Handle(
        UnpublishPropertyCommand request,
        CancellationToken cancellationToken)
    {
        var property = await _repository.GetByIdWithDetailsAsync(
            request.PropertyId,
            cancellationToken);

        if (property is null || property.IsDeleted)
            throw new NotFoundException("Property was not found.");

        if (!request.IsAdmin && property.OwnerId != request.RequestingUserId)
            throw new ForbiddenException("Only the property owner or an administrator can hide this property.");

        // Idempotent: hiding what is already hidden (or taken down, or expired) changes nothing.
        if (!property.IsPublished)
            return;

        // The listing keeps its place in the owner's plan quota and keeps its expiry date: hiding
        // is a pause in visibility, not in the clock, and it must not free a slot to be refilled.
        property.Unpublish();

        _repository.Update(property);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }
}
