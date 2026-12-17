using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Ai;
using HudhudNestApi.Application.Listings.DTOs;
using HudhudNestApi.Application.Listings.Mappers;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Ai;

/// <summary>
/// Reloads the cards of earlier answers. Only listings the public detail page would show are returned
/// (<see cref="Property.PubliclyViewable"/>), mapped with the public mapper, so hidden exact locations stay hidden.
/// </summary>
public sealed class AiListingReader : IAiListingReader
{
    private const int MaxIds = 60;

    private readonly AppDbContext _db;
    private readonly HudhudNestApi.Application.Common.Interfaces.IImageDeliveryService _images;

    public AiListingReader(AppDbContext db, HudhudNestApi.Application.Common.Interfaces.IImageDeliveryService images)
    {
        _db = db;
        _images = images;
    }

    public async Task<IReadOnlyList<PropertyDto>> GetPublicAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default)
    {
        var wanted = ids.Distinct().Take(MaxIds).ToList();
        if (wanted.Count == 0)
            return Array.Empty<PropertyDto>();

        var now = DateTime.UtcNow;
        var rows = await _db.Properties.AsNoTracking()
            .Include(p => p.Owner)
            .Include(p => p.Images.Where(i => i.IsMain))
            .Where(p => wanted.Contains(p.Id))
            .Where(Property.PubliclyViewable(now))
            .ToListAsync(ct);

        return rows.Select(p => PropertyMapper.ToDto(p, now, images: _images)).ToList();
    }
}
