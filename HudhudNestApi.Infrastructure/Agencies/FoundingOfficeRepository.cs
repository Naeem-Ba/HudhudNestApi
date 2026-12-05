using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Agencies.Founding;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Agencies;

public sealed class FoundingOfficeRepository : IFoundingOfficeRepository
{
    private readonly AppDbContext _db;

    public FoundingOfficeRepository(AppDbContext db) => _db = db;

    public Task<FoundingOfficeBadge?> GetBadgeForUpdateAsync(Guid agencyId, CancellationToken ct = default)
        => _db.FoundingOfficeBadges.FirstOrDefaultAsync(b => b.AgencyId == agencyId, ct);

    public async Task AddBadgeAsync(FoundingOfficeBadge badge, CancellationToken ct = default)
        => await _db.FoundingOfficeBadges.AddAsync(badge, ct);

    public async Task AddEventAsync(FoundingOfficeEvent history, CancellationToken ct = default)
        => await _db.FoundingOfficeEvents.AddAsync(history, ct);

    public Task<FoundingOfficeRegionalTarget?> GetTargetForUpdateAsync(int governorateId, CancellationToken ct = default)
        => _db.FoundingOfficeRegionalTargets.FirstOrDefaultAsync(t => t.GovernorateId == governorateId, ct);

    public async Task AddTargetAsync(FoundingOfficeRegionalTarget target, CancellationToken ct = default)
        => await _db.FoundingOfficeRegionalTargets.AddAsync(target, ct);

    public Task<bool> GovernorateExistsAsync(int governorateId, CancellationToken ct = default)
        => _db.Governorates.AsNoTracking().AnyAsync(g => g.Id == governorateId, ct);

    public Task<int> CountActiveInGovernorateAsync(int governorateId, CancellationToken ct = default)
        => (from b in _db.FoundingOfficeBadges.AsNoTracking()
            join a in _db.Agencies.AsNoTracking() on b.AgencyId equals a.Id
            where b.Status == FoundingOfficeBadgeStatus.Active && !a.IsDeleted && a.GovernorateId == governorateId
            select b.Id).CountAsync(ct);

    public Task<int?> GetTargetCountAsync(int governorateId, CancellationToken ct = default)
        => _db.FoundingOfficeRegionalTargets.AsNoTracking()
            .Where(t => t.GovernorateId == governorateId)
            .Select(t => t.TargetCount)
            .FirstOrDefaultAsync(ct);
}
