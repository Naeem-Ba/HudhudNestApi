using FluentValidation.Results;
using MediatR;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Domain.Listings.Enums;

namespace HudhudNestApi.Application.Listings.Videos;

public sealed record ConfirmPropertyVideoCommand(Guid PropertyId, Guid SessionId, Guid UserId)
    : IRequest<PropertyVideoDto>;

/// <summary>
/// Step 2: the browser says the upload finished. The SERVER now reads the stored file's facts from the media store
/// and applies <see cref="PropertyVideoPolicy"/>. A file that breaks a rule (or cannot be read) is deleted from the
/// store and its row removed, and nothing changes on the listing. On success the new video becomes the listing's
/// only Ready video in one save; the file it replaces is deleted only after that save succeeded, so a failure
/// anywhere leaves the listing with the video it had.
/// </summary>
public sealed class ConfirmPropertyVideoCommandHandler : IRequestHandler<ConfirmPropertyVideoCommand, PropertyVideoDto>
{
    private readonly IPropertyOwnershipService _ownership;
    private readonly IPropertyVideoRepository _videos;
    private readonly IMediaStorageService _storage;
    private readonly IUnitOfWork _uow;
    private readonly ILogger<ConfirmPropertyVideoCommandHandler> _logger;

    public ConfirmPropertyVideoCommandHandler(
        IPropertyOwnershipService ownership, IPropertyVideoRepository videos, IMediaStorageService storage,
        IUnitOfWork uow, ILogger<ConfirmPropertyVideoCommandHandler> logger)
    {
        _ownership = ownership;
        _videos = videos;
        _storage = storage;
        _uow = uow;
        _logger = logger;
    }

    public async Task<PropertyVideoDto> Handle(ConfirmPropertyVideoCommand request, CancellationToken ct)
    {
        await _ownership.EnsureOwnerAsync(request.PropertyId, request.UserId, "add a video to", ct);

        var pending = await _videos.GetAsync(request.PropertyId, request.SessionId, ct)
            ?? throw new NotFoundException("Video upload session was not found.");

        if (pending.Status == PropertyVideoStatus.Ready)
            return ToDto(pending); // a repeated confirm (double tap, retry after a lost response) changes nothing

        var info = await _storage.GetVideoAssetAsync(pending.PublicId, ct);

        // The asset must be the one this session authorised (the public id was fixed by the server when it signed).
        if (info is not null && !string.Equals(info.PublicId, pending.PublicId, StringComparison.Ordinal))
            info = null;

        var problem = PropertyVideoPolicy.Validate(info);
        if (problem is not null)
        {
            await DiscardAsync(pending.PublicId, ct);
            _videos.Remove(pending);
            await _uow.SaveChangesAsync(ct);
            throw new ValidationException([new ValidationFailure("Video", problem) { ErrorCode = problem }]);
        }

        var all = await _videos.GetAllOfPropertyAsync(request.PropertyId, ct);
        var replaced = all.Where(v => v.Status == PropertyVideoStatus.Ready && v.Id != pending.Id).ToList();

        pending.MarkReady(
            info!.SecureUrl ?? throw new InvalidOperationException("The media store returned no URL for the video."),
            _storage.BuildVideoPosterUrl(pending.PublicId),
            info.DurationSeconds!.Value,
            info.Bytes!.Value,
            info.Format!.ToLowerInvariant(),
            info.VideoCodec!,
            info.AudioCodec,
            DateTime.UtcNow);

        // One save: the old Ready row goes and the new one becomes Ready together (the unique index allows only one).
        foreach (var old in replaced)
            _videos.Remove(old);
        await _uow.SaveChangesAsync(ct);

        // Only now, with the new video safely stored and recorded, is the replaced file deleted.
        foreach (var old in replaced)
            await DiscardAsync(old.PublicId, ct);

        return ToDto(pending);
    }

    private async Task DiscardAsync(string publicId, CancellationToken ct)
    {
        try
        {
            await _storage.DeleteVideoAsync(publicId, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not delete the video file {PublicId} from the media store.", publicId);
        }
    }

    private static PropertyVideoDto ToDto(Domain.Listings.Entities.PropertyVideo v)
        => new(v.Url ?? string.Empty, v.PosterUrl, v.DurationSeconds, v.SizeBytes);
}
