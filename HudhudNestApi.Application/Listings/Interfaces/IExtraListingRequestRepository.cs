using HudhudNestApi.Domain.Listings.Entities;

namespace HudhudNestApi.Application.Listings.Interfaces;

/// <summary>Persistence seam for paid "one more listing" requests (see <see cref="ExtraListingRequest"/>).</summary>
public interface IExtraListingRequestRepository
{
    Task<ExtraListingRequest?> GetByIdAsync(Guid id, CancellationToken ct = default);

    /// <summary>The owner's outstanding (Pending) request, if any.</summary>
    Task<ExtraListingRequest?> GetPendingByUserAsync(Guid userId, CancellationToken ct = default);

    /// <summary>The owner's oldest unspent (Approved) permission, tracked so the caller can spend it, or null.</summary>
    Task<ExtraListingRequest?> GetNextApprovedAsync(Guid userId, CancellationToken ct = default);

    /// <summary>How many unspent (Approved) permissions the owner holds.</summary>
    Task<int> CountApprovedAsync(Guid userId, CancellationToken ct = default);

    Task AddAsync(ExtraListingRequest request, CancellationToken ct = default);
}
