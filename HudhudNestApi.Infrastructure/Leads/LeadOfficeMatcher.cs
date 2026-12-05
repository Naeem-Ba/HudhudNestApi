using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Leads;
using HudhudNestApi.Application.Valuation.Interfaces;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Leads;
using HudhudNestApi.Infrastructure.Agencies;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Leads;

/// <summary>
/// See <see cref="LeadDistributionService"/> for the rule. An office matches a place when the place is its own address,
/// one of its branches, or an area the owner declared; being merely close is not enough, and the matcher never looks at
/// distance. Neighbouring governorates come from the same provider valuation matching uses.
/// </summary>
public sealed class LeadOfficeMatcher : ILeadOfficeMatcher
{
    private readonly AppDbContext _db;
    private readonly IGovernorateNeighborProvider _neighbors;

    public LeadOfficeMatcher(AppDbContext db, IGovernorateNeighborProvider neighbors)
    {
        _db = db;
        _neighbors = neighbors;
    }

    private IQueryable<Agency> Eligible(LeadKind kind, DateTime now)
    {
        var q = ListedOffices.Query(_db, now).Where(a => a.LeadsBlockedAt == null);
        return kind == LeadKind.Buy ? q.Where(a => a.AcceptsBuyLeads) : q.Where(a => a.AcceptsRentLeads);
    }

    public async Task<bool> CanReceiveAsync(Guid agencyId, LeadKind kind, CancellationToken ct = default)
        => await Eligible(kind, DateTime.UtcNow).AnyAsync(a => a.Id == agencyId, ct);

    public async Task<IReadOnlyList<LeadOfficeMatch>> MatchAsync(
        LeadMatchRequest request, IReadOnlyCollection<Guid> exclude, int max, int minimumCoverage, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var chosen = new List<LeadOfficeMatch>();
        var skip = new HashSet<Guid>(exclude);
        var eligible = Eligible(request.Kind, now);

        if (request.NeighborhoodId is { } n)
        {
            await AddLevelAsync(chosen, skip, max, LeadMatchLevel.Neighborhood, now, ct, eligible.Where(a =>
                a.NeighborhoodId == n
                || _db.AgencyBranches.Any(b => b.AgencyId == a.Id && !b.IsDeleted && b.NeighborhoodId == n)));
        }

        if (request.DistrictId is { } d && chosen.Count < max)
        {
            var g = request.GovernorateId;
            await AddLevelAsync(chosen, skip, max, LeadMatchLevel.District, now, ct, eligible.Where(a =>
                a.DistrictId == d
                || _db.AgencyBranches.Any(b => b.AgencyId == a.Id && !b.IsDeleted && b.DistrictId == d)
                || _db.AgencyCoverageAreas.Any(c => c.AgencyId == a.Id && c.GovernorateId == g && (c.DistrictId == null || c.DistrictId == d))));
        }

        if (chosen.Count < max)
        {
            var g = request.GovernorateId;
            await AddLevelAsync(chosen, skip, max, LeadMatchLevel.Governorate, now, ct, eligible.Where(a =>
                a.GovernorateId == g
                || _db.AgencyBranches.Any(b => b.AgencyId == a.Id && !b.IsDeleted && b.GovernorateId == g)
                || _db.AgencyCoverageAreas.Any(c => c.AgencyId == a.Id && c.GovernorateId == g)));
        }

        // Neighbouring governorates only when the visitor's own governorate could not supply the minimum.
        if (chosen.Count < Math.Min(minimumCoverage, max))
        {
            var neighborIds = await _neighbors.GetNeighborIdsAsync(request.GovernorateId, ct);
            if (neighborIds.Count > 0)
            {
                await AddLevelAsync(chosen, skip, Math.Min(minimumCoverage, max), LeadMatchLevel.NeighboringGovernorate, now, ct, eligible.Where(a =>
                    (a.GovernorateId != null && neighborIds.Contains(a.GovernorateId.Value))
                    || _db.AgencyBranches.Any(b => b.AgencyId == a.Id && !b.IsDeleted && neighborIds.Contains(b.GovernorateId))));
            }
        }

        return chosen;
    }

    private async Task AddLevelAsync(
        List<LeadOfficeMatch> chosen, HashSet<Guid> skip, int limit, LeadMatchLevel level, DateTime now, CancellationToken ct,
        IQueryable<Agency> candidates)
    {
        var room = limit - chosen.Count;
        if (room <= 0) return;

        var weekAgo = now.AddDays(-7);
        var skipIds = skip.ToList();

        var ids = await candidates
            .Where(a => !skipIds.Contains(a.Id))
            // Fairness first: the office with the fewest leads this week goes first, so one office cannot take everything.
            .OrderBy(a => _db.LeadAssignments.Count(x => x.AgencyId == a.Id && x.CreatedAt >= weekAgo))
            .ThenByDescending(a => a.VerificationStatus == AgencyVerificationStatus.Verified)
            .ThenBy(a => a.RequiresManualReview)
            .ThenBy(a => a.CreatedAt)
            .ThenBy(a => a.Id)
            .Select(a => a.Id)
            .Take(room)
            .ToListAsync(ct);

        foreach (var id in ids)
        {
            if (skip.Add(id)) chosen.Add(new LeadOfficeMatch(id, level));
        }
    }
}
