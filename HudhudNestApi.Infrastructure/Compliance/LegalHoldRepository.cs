using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Compliance;
using HudhudNestApi.Domain.Compliance.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Compliance;

public sealed class LegalHoldRepository : ILegalHoldRepository
{
    private readonly AppDbContext _db;

    public LegalHoldRepository(AppDbContext db) => _db = db;

    public void Add(LegalHold hold) => _db.LegalHolds.Add(hold);

    public Task<LegalHold?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => _db.LegalHolds.FirstOrDefaultAsync(h => h.Id == id, ct);

    public Task<bool> HasActiveHoldAsync(Guid userAccountId, CancellationToken ct = default)
        => _db.LegalHolds.AnyAsync(h => h.UserAccountId == userAccountId && h.ReleasedAtUtc == null, ct);

    public async Task<IReadOnlyList<LegalHold>> ListAsync(Guid? userAccountId, bool activeOnly, CancellationToken ct = default)
    {
        var query = _db.LegalHolds.AsNoTracking().AsQueryable();
        if (userAccountId is { } id)
            query = query.Where(h => h.UserAccountId == id);
        if (activeOnly)
            query = query.Where(h => h.ReleasedAtUtc == null);
        return await query.OrderByDescending(h => h.PlacedAtUtc).Take(500).ToListAsync(ct);
    }
}
