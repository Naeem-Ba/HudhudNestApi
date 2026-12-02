using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Videos;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Listings.Enums;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Repositories;

public sealed class PropertyVideoRepository : IPropertyVideoRepository
{
    private readonly AppDbContext _db;

    public PropertyVideoRepository(AppDbContext db) => _db = db;

    public Task<PropertyVideo?> GetAsync(Guid propertyId, Guid videoId, CancellationToken ct = default)
        => _db.PropertyVideos.FirstOrDefaultAsync(v => v.Id == videoId && v.PropertyId == propertyId, ct);

    public async Task<IReadOnlyList<PropertyVideo>> GetAllOfPropertyAsync(Guid propertyId, CancellationToken ct = default)
        => await _db.PropertyVideos.Where(v => v.PropertyId == propertyId).ToListAsync(ct);

    public Task<int> CountSessionsSinceAsync(Guid propertyId, DateTime sinceUtc, CancellationToken ct = default)
        => _db.PropertyVideos.CountAsync(v => v.PropertyId == propertyId && v.CreatedAt >= sinceUtc, ct);

    public void Add(PropertyVideo video) => _db.PropertyVideos.Add(video);

    public void Remove(PropertyVideo video) => _db.PropertyVideos.Remove(video);
}

public sealed class PropertyVideoCleanup : IPropertyVideoCleanup
{
    private readonly AppDbContext _db;
    private readonly IMediaStorageService _storage;
    private readonly ILogger<PropertyVideoCleanup> _logger;

    public PropertyVideoCleanup(AppDbContext db, IMediaStorageService storage, ILogger<PropertyVideoCleanup> logger)
    {
        _db = db;
        _storage = storage;
        _logger = logger;
    }

    public async Task DeleteForPropertiesAsync(IReadOnlyCollection<Guid> propertyIds, CancellationToken ct = default)
    {
        if (propertyIds.Count == 0)
            return;

        var videos = await _db.PropertyVideos.Where(v => propertyIds.Contains(v.PropertyId)).ToListAsync(ct);
        await DeleteAsync(videos, ct);
    }

    public async Task<int> SweepStalePendingAsync(DateTime utcNow, CancellationToken ct = default)
    {
        var cutoff = utcNow - PropertyVideoPolicy.PendingMaxAge;
        var stale = await _db.PropertyVideos
            .Where(v => v.Status == PropertyVideoStatus.Pending && v.CreatedAt < cutoff)
            .OrderBy(v => v.CreatedAt)
            .Take(200)
            .ToListAsync(ct);

        await DeleteAsync(stale, ct);
        return stale.Count;
    }

    // The file is deleted first and the row only when that worked (or the file is already gone), so a store outage
    // leaves the row for the next sweep instead of an orphaned file nobody can find.
    private async Task DeleteAsync(List<PropertyVideo> videos, CancellationToken ct)
    {
        foreach (var video in videos)
        {
            try
            {
                await _storage.DeleteVideoAsync(video.PublicId, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Could not delete the video file {PublicId}; its row is kept for the next clean-up.", video.PublicId);
                continue;
            }

            _db.PropertyVideos.Remove(video);
        }

        await _db.SaveChangesAsync(ct);
    }
}
