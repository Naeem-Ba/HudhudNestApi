using HudhudNestApi.Domain.Listings.Entities;

namespace HudhudNestApi.Application.Listings.Videos;

public interface IPropertyVideoRepository
{
    Task<PropertyVideo?> GetAsync(Guid propertyId, Guid videoId, CancellationToken ct = default);
    Task<IReadOnlyList<PropertyVideo>> GetAllOfPropertyAsync(Guid propertyId, CancellationToken ct = default);
    Task<int> CountSessionsSinceAsync(Guid propertyId, DateTime sinceUtc, CancellationToken ct = default);
    void Add(PropertyVideo video);
    void Remove(PropertyVideo video);
}

/// <summary>Removes the stored files (and rows) of listings that are going away, and of uploads nobody finished.</summary>
public interface IPropertyVideoCleanup
{
    /// <summary>Deletes every video row and stored file of these listings. Best effort per file: one failure never stops the rest.</summary>
    Task DeleteForPropertiesAsync(IReadOnlyCollection<Guid> propertyIds, CancellationToken ct = default);

    /// <summary>Deletes Pending uploads older than <see cref="PropertyVideoPolicy.PendingMaxAge"/>. Returns how many were removed.</summary>
    Task<int> SweepStalePendingAsync(DateTime utcNow, CancellationToken ct = default);
}
