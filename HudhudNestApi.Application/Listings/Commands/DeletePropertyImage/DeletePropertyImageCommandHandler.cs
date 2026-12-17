using MediatR;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.DTOs;
using HudhudNestApi.Application.Listings.Interfaces;

namespace HudhudNestApi.Application.Listings.Commands.DeletePropertyImage;

public sealed class DeletePropertyImageCommandHandler
    : IRequestHandler<DeletePropertyImageCommand, PropertyImageMutationResult>
{
    private readonly IPropertyImageRepository _images;
    private readonly IPropertyOwnershipService _ownership;
    private readonly IMediaStorageService _storage;
    private readonly IUnitOfWork _uow;

    public DeletePropertyImageCommandHandler(
        IPropertyImageRepository images,
        IPropertyOwnershipService ownership,
        IMediaStorageService storage,
        IUnitOfWork uow)
    {
        _images = images;
        _ownership = ownership;
        _storage = storage;
        _uow = uow;
    }

    public async Task<PropertyImageMutationResult> Handle(
        DeletePropertyImageCommand request,
        CancellationToken cancellationToken)
    {
        // Phase 14 (D14): an administrator may remove a single offending photo without taking the
        // whole listing down. The controller records it in the audit log.
        if (!request.IsAdmin)
        {
            try
            {
                await _ownership.EnsureOwnerAsync(
                    request.PropertyId,
                    request.UserId,
                    operation: "delete images from",
                    ct: cancellationToken);
            }
            catch (NotFoundException)
            {
                return PropertyImageMutationResult.NotFound();
            }
            catch (ForbiddenException)
            {
                return PropertyImageMutationResult.Forbidden();
            }
        }

        var property = await _images.GetPropertyWithImagesAsync(request.PropertyId, cancellationToken);
        if (property is null)
            return PropertyImageMutationResult.NotFound();

        var image = property.Images.FirstOrDefault(i => i.Id == request.ImageId);
        if (image is null)
            return PropertyImageMutationResult.NotFound();

        var wasMain = image.IsMain;
        var publicId = image.PublicId;

        // The file goes first. A photo whose original could not be removed from the provider must stay in the database:
        // dropping the row first would leave an unreferenced original (possibly a private, unwatermarked one) that nobody
        // can find or retry. A missing file counts as deleted (the provider call is idempotent), so retrying is safe.
        if (!string.IsNullOrWhiteSpace(publicId))
        {
            try
            {
                await _storage.DeleteImageAsync(publicId, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return PropertyImageMutationResult.StorageFailed("تعذّر حذف الصورة من خدمة التخزين الآن. لم يتم حذفها، حاول مرة أخرى.");
            }
        }

        // PropertyImage is soft-deleted, and IX_PropertyImages_OneMainPerProperty (unique on
        // PropertyId WHERE IsMain) does not look at IsDeleted. The removed row must therefore give
        // up IsMain first, and it must be saved BEFORE the replacement is promoted: both writes in
        // one SaveChanges are not ordered, and the index is checked per statement.
        image.IsMain = false;
        _images.Remove(image);
        await _uow.SaveChangesAsync(cancellationToken);

        if (wasMain)
        {
            var replacement = property.Images
                .Where(candidate => candidate.Id != request.ImageId)
                .OrderBy(candidate => candidate.SortOrder)
                .FirstOrDefault();

            if (replacement is not null)
            {
                replacement.IsMain = true;
                await _uow.SaveChangesAsync(cancellationToken);
            }
        }

        return PropertyImageMutationResult.Success();
    }
}
