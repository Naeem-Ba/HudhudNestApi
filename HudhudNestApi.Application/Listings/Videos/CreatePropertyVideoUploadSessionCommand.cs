using FluentValidation.Results;
using MediatR;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Common.Enums;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Models;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Listings.Enums;

namespace HudhudNestApi.Application.Listings.Videos;

public sealed record CreatePropertyVideoUploadSessionCommand(Guid PropertyId, Guid UserId)
    : IRequest<PropertyVideoUploadSessionDto>;

/// <summary>
/// Step 1 of adding or replacing a video: the owner asks for permission to upload one. The server decides the asset
/// name and folder and signs the request, so the browser cannot upload anywhere else or as anything else. Nothing is
/// shown on the listing until step 2 (confirm) has verified the stored file.
/// </summary>
public sealed class CreatePropertyVideoUploadSessionCommandHandler
    : IRequestHandler<CreatePropertyVideoUploadSessionCommand, PropertyVideoUploadSessionDto>
{
    private readonly IPropertyOwnershipService _ownership;
    private readonly IPropertyVideoRepository _videos;
    private readonly IMediaStorageService _storage;
    private readonly IMediaFolderBuilder _folders;
    private readonly IUnitOfWork _uow;
    private readonly ILogger<CreatePropertyVideoUploadSessionCommandHandler> _logger;

    public CreatePropertyVideoUploadSessionCommandHandler(
        IPropertyOwnershipService ownership, IPropertyVideoRepository videos, IMediaStorageService storage,
        IMediaFolderBuilder folders, IUnitOfWork uow, ILogger<CreatePropertyVideoUploadSessionCommandHandler> logger)
    {
        _ownership = ownership;
        _videos = videos;
        _storage = storage;
        _folders = folders;
        _uow = uow;
        _logger = logger;
    }

    public async Task<PropertyVideoUploadSessionDto> Handle(
        CreatePropertyVideoUploadSessionCommand request, CancellationToken ct)
    {
        await _ownership.EnsureOwnerAsync(request.PropertyId, request.UserId, "upload a video to", ct);

        var now = DateTime.UtcNow;
        var sessionsToday = await _videos.CountSessionsSinceAsync(request.PropertyId, now.AddDays(-1), ct);
        if (sessionsToday >= PropertyVideoPolicy.MaxUploadSessionsPerPropertyPerDay)
            throw new ConflictException("Too many video upload attempts for this listing today.", PropertyVideoPolicy.UploadLimit);

        // An unfinished earlier attempt is replaced, not piled up: its stored file (if any) goes with its row.
        var stale = (await _videos.GetAllOfPropertyAsync(request.PropertyId, ct))
            .Where(v => v.Status == PropertyVideoStatus.Pending)
            .ToList();

        var folder = _folders.BuildFolder(MediaEntityType.Property, request.PropertyId, MediaCategories.Video);
        var ticket = _storage.CreateVideoUploadTicket(folder, Guid.NewGuid().ToString("N"), PropertyVideoPolicy.UploadTicketLifetime);

        var pending = PropertyVideo.CreatePending(request.PropertyId, ticket.PublicId);
        _videos.Add(pending);
        foreach (var old in stale)
            _videos.Remove(old);
        await _uow.SaveChangesAsync(ct);

        foreach (var old in stale)
        {
            try { await _storage.DeleteVideoAsync(old.PublicId, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The row is gone, so the sweep cannot find this file any more. An attempt that never finished
                // uploading usually has no file at all; any other failure is left in the log.
                _logger.LogWarning(ex, "Could not delete the unfinished video upload {PublicId} of property {PropertyId}.",
                    old.PublicId, request.PropertyId);
            }
        }

        return new PropertyVideoUploadSessionDto(
            pending.Id, ticket.UploadUrl, ticket.ApiKey, ticket.Timestamp, ticket.Signature, ticket.PublicId,
            ticket.AllowedFormats, PropertyVideoPolicy.MaxBytes, PropertyVideoPolicy.MaxDurationSeconds);
    }
}
