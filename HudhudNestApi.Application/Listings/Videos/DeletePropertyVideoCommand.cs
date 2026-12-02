using MediatR;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Interfaces;

namespace HudhudNestApi.Application.Listings.Videos;

public sealed record DeletePropertyVideoCommand(Guid PropertyId, Guid UserId) : IRequest;

/// <summary>Removes the listing's video (and any unfinished upload). The photos are not touched. Idempotent: no video is not an error.</summary>
public sealed class DeletePropertyVideoCommandHandler : IRequestHandler<DeletePropertyVideoCommand>
{
    private readonly IPropertyOwnershipService _ownership;
    private readonly IPropertyVideoRepository _videos;
    private readonly IMediaStorageService _storage;
    private readonly IUnitOfWork _uow;
    private readonly ILogger<DeletePropertyVideoCommandHandler> _logger;

    public DeletePropertyVideoCommandHandler(
        IPropertyOwnershipService ownership, IPropertyVideoRepository videos, IMediaStorageService storage,
        IUnitOfWork uow, ILogger<DeletePropertyVideoCommandHandler> logger)
    {
        _ownership = ownership;
        _videos = videos;
        _storage = storage;
        _uow = uow;
        _logger = logger;
    }

    public async Task Handle(DeletePropertyVideoCommand request, CancellationToken ct)
    {
        await _ownership.EnsureOwnerAsync(request.PropertyId, request.UserId, "delete the video of", ct);

        var all = await _videos.GetAllOfPropertyAsync(request.PropertyId, ct);
        if (all.Count == 0)
            return;

        foreach (var video in all)
            _videos.Remove(video);
        await _uow.SaveChangesAsync(ct);

        foreach (var video in all)
        {
            try
            {
                await _storage.DeleteVideoAsync(video.PublicId, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Could not delete the video file {PublicId} of property {PropertyId}.", video.PublicId, request.PropertyId);
            }
        }
    }
}
