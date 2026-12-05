using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Site;
using HudhudNestApi.Domain.Site;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Site;

public sealed class SocialLinkRepository : ISocialLinkRepository
{
    private readonly AppDbContext _db;

    public SocialLinkRepository(AppDbContext db) => _db = db;

    public async Task<IReadOnlyList<SiteSocialLink>> ListAsync(CancellationToken ct = default)
        => await _db.SiteSocialLinks.AsNoTracking().ToListAsync(ct);

    public Task<SiteSocialLink?> GetAsync(SiteSocialPlatform platform, CancellationToken ct = default)
        => _db.SiteSocialLinks.FirstOrDefaultAsync(l => l.Platform == platform, ct);

    public async Task AddAsync(SiteSocialLink link, CancellationToken ct = default) => await _db.SiteSocialLinks.AddAsync(link, ct);
}
