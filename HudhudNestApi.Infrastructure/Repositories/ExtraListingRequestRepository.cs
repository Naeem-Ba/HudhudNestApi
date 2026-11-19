using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Listings.Enums;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Repositories;

public sealed class ExtraListingRequestRepository : IExtraListingRequestRepository
{
    private readonly AppDbContext _db;

    public ExtraListingRequestRepository(AppDbContext db) => _db = db;

    public Task<ExtraListingRequest?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => _db.ExtraListingRequests.FirstOrDefaultAsync(r => r.Id == id, ct);

    public Task<ExtraListingRequest?> GetPendingByUserAsync(Guid userId, CancellationToken ct = default)
        => _db.ExtraListingRequests.FirstOrDefaultAsync(
            r => r.UserId == userId && r.Status == ExtraListingRequestStatus.Pending, ct);

    public Task<ExtraListingRequest?> GetNextApprovedAsync(Guid userId, CancellationToken ct = default)
        => _db.ExtraListingRequests
            .Where(r => r.UserId == userId && r.Status == ExtraListingRequestStatus.Approved)
            .OrderBy(r => r.ResolvedAt)
            .FirstOrDefaultAsync(ct);

    public Task<int> CountApprovedAsync(Guid userId, CancellationToken ct = default)
        => _db.ExtraListingRequests.CountAsync(
            r => r.UserId == userId && r.Status == ExtraListingRequestStatus.Approved, ct);

    public async Task AddAsync(ExtraListingRequest request, CancellationToken ct = default)
        => await _db.ExtraListingRequests.AddAsync(request, ct);
}
