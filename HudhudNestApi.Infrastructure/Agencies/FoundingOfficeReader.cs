using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Agencies.Founding;
using HudhudNestApi.Application.Common.Paging;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Agencies.Founding;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Agencies;

/// <summary>
/// Untracked projections for the Founding Offices admin section. Every method issues a constant number of commands
/// (grouped aggregates joined in memory over the handful of governorates), never one query per office or province.
///
/// Geography: an office is placed by its structured governorate/district (Agency.GovernorateId/DistrictId, the same
/// lookup tables the rest of the platform uses). An office with none is "unclassified" and is never assigned a guessed
/// governorate. Current counts follow the office's present governorate; granted/withdrawn counts follow the
/// governorate stored on the history row when it happened.
/// </summary>
public sealed class FoundingOfficeReader : IFoundingOfficeReader
{
    private const string LikeEscape = "\\";
    private readonly AppDbContext _db;

    public FoundingOfficeReader(AppDbContext db) => _db = db;

    private sealed class Holder
    {
        public Guid AgencyId { get; init; }
        public int? GovernorateId { get; init; }
        public int? DistrictId { get; init; }
    }

    private IQueryable<Holder> ActiveHolders()
        => from b in _db.FoundingOfficeBadges.AsNoTracking()
           join a in _db.Agencies.AsNoTracking() on b.AgencyId equals a.Id
           where b.Status == FoundingOfficeBadgeStatus.Active && !a.IsDeleted
           select new Holder { AgencyId = a.Id, GovernorateId = a.GovernorateId, DistrictId = a.DistrictId };

    public async Task<FoundingOfficeStatisticsDto> GetStatisticsAsync(DateTime nowUtc, CancellationToken ct = default)
    {
        var holders = ActiveHolders();
        var current = await holders.CountAsync(ct);
        var unclassified = await holders.CountAsync(h => h.GovernorateId == null, ct);
        var provinces = await holders.Where(h => h.GovernorateId != null).Select(h => h.GovernorateId).Distinct().CountAsync(ct);
        var historical = await _db.FoundingOfficeBadges.AsNoTracking().CountAsync(ct);
        var revocations = await _db.FoundingOfficeEvents.AsNoTracking().CountAsync(e => e.Type == FoundingOfficeEventType.Revoked, ct);
        var since = nowUtc.AddDays(-30);
        var last30 = await _db.FoundingOfficeEvents.AsNoTracking()
            .Where(e => e.Type == FoundingOfficeEventType.Granted && e.CreatedAt >= since)
            .Select(e => e.AgencyId).Distinct().CountAsync(ct);

        return new FoundingOfficeStatisticsDto(current, historical, revocations, provinces, last30, unclassified);
    }

    private sealed record Counts(int? Key, int Count);

    private async Task<List<FoundingOfficeProvinceDto>> BuildProvincesAsync(CancellationToken ct)
    {
        var governorates = await _db.Governorates.AsNoTracking()
            .Where(g => g.IsActive)
            .OrderBy(g => g.SortOrder).ThenBy(g => g.Id)
            .Select(g => new { g.Id, g.NameAr, g.NameEn, g.NameDe, g.NameTr })
            .ToListAsync(ct);

        var current = (await ActiveHolders().GroupBy(h => h.GovernorateId)
                .Select(g => new Counts(g.Key, g.Count())).ToListAsync(ct))
            .ToDictionary(c => c.Key ?? 0, c => c.Count);

        var granted = (await _db.FoundingOfficeEvents.AsNoTracking()
                .Where(e => e.Type == FoundingOfficeEventType.Granted)
                .GroupBy(e => e.GovernorateIdAtTime)
                .Select(g => new Counts(g.Key, g.Select(e => e.AgencyId).Distinct().Count())).ToListAsync(ct))
            .ToDictionary(c => c.Key ?? 0, c => c.Count);

        var revoked = (await _db.FoundingOfficeEvents.AsNoTracking()
                .Where(e => e.Type == FoundingOfficeEventType.Revoked)
                .GroupBy(e => e.GovernorateIdAtTime)
                .Select(g => new Counts(g.Key, g.Count())).ToListAsync(ct))
            .ToDictionary(c => c.Key ?? 0, c => c.Count);

        var targets = await _db.FoundingOfficeRegionalTargets.AsNoTracking()
            .Where(t => t.TargetCount != null)
            .ToDictionaryAsync(t => t.GovernorateId, t => t.TargetCount, ct);

        var total = current.Values.Sum();

        FoundingOfficeProvinceDto Row(int? id, string? ar, string? en, string? de, string? tr)
        {
            var key = id ?? 0;
            var cur = current.GetValueOrDefault(key);
            int? target = id is { } gid && targets.TryGetValue(gid, out var t) ? t : null;
            return new FoundingOfficeProvinceDto(
                id, ar, en, de, tr, cur,
                granted.GetValueOrDefault(key), revoked.GetValueOrDefault(key),
                total == 0 ? 0 : Math.Round(cur * 100d / total, 1),
                target, FoundingOfficeTargetStates.Of(target, cur),
                target is { } tv ? Math.Max(0, tv - cur) : null);
        }

        var rows = governorates.Select(g => Row(g.Id, g.NameAr, g.NameEn, g.NameDe, g.NameTr)).ToList();

        // Offices with no governorate on record are reported as their own row; they are never put in a guessed one.
        if (current.ContainsKey(0) || granted.ContainsKey(0) || revoked.ContainsKey(0))
            rows.Add(Row(null, null, null, null, null));

        return rows;
    }

    public async Task<IReadOnlyList<FoundingOfficeProvinceDto>> GetProvincesAsync(
        string? search, string sortBy, bool descending, bool onlyWithTarget, CancellationToken ct = default)
    {
        var rows = await BuildProvincesAsync(ct);
        var unclassified = rows.FirstOrDefault(r => r.GovernorateId is null);
        var provinces = rows.Where(r => r.GovernorateId is not null);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            bool Match(string? v) => v is not null && v.Contains(s, StringComparison.OrdinalIgnoreCase);
            provinces = provinces.Where(r => Match(r.NameAr) || Match(r.NameEn) || Match(r.NameDe) || Match(r.NameTr));
        }

        if (onlyWithTarget)
            provinces = provinces.Where(r => r.TargetCount is not null);

        IOrderedEnumerable<FoundingOfficeProvinceDto> ordered = sortBy switch
        {
            "name" => descending ? provinces.OrderByDescending(r => r.NameEn) : provinces.OrderBy(r => r.NameEn),
            "granted" => descending ? provinces.OrderByDescending(r => r.GrantedHistoricalCount) : provinces.OrderBy(r => r.GrantedHistoricalCount),
            "revoked" => descending ? provinces.OrderByDescending(r => r.RevokedCount) : provinces.OrderBy(r => r.RevokedCount),
            // Provinces without a target have nothing remaining to rank; they go last either way.
            "remaining" => descending
                ? provinces.OrderByDescending(r => r.Remaining ?? -1)
                : provinces.OrderBy(r => r.Remaining ?? int.MaxValue),
            _ => descending ? provinces.OrderByDescending(r => r.CurrentCount) : provinces.OrderBy(r => r.CurrentCount),
        };

        var result = ordered.ThenBy(r => r.NameEn).ToList();

        // The unclassified row is not a governorate: it follows the search only when nothing was searched or filtered.
        if (unclassified is not null && string.IsNullOrWhiteSpace(search) && !onlyWithTarget)
            result.Add(unclassified);

        return result;
    }

    public async Task<FoundingOfficeProvinceDetailDto?> GetProvinceDetailAsync(int governorateId, CancellationToken ct = default)
    {
        var province = (await BuildProvincesAsync(ct)).FirstOrDefault(r => r.GovernorateId == governorateId);
        if (province is null) return null;

        var districts = await _db.Districts.AsNoTracking()
            .Where(d => d.GovernorateId == governorateId && d.IsActive)
            .OrderBy(d => d.SortOrder).ThenBy(d => d.Id)
            .Select(d => new { d.Id, d.NameAr, d.NameEn, d.NameDe, d.NameTr })
            .ToListAsync(ct);

        var counts = (await ActiveHolders().Where(h => h.GovernorateId == governorateId)
                .GroupBy(h => h.DistrictId).Select(g => new Counts(g.Key, g.Count())).ToListAsync(ct))
            .ToDictionary(c => c.Key ?? 0, c => c.Count);

        var rows = districts
            .Select(d => new FoundingOfficeDistrictDto(d.Id, d.NameAr, d.NameEn, d.NameDe, d.NameTr, counts.GetValueOrDefault(d.Id)))
            .OrderByDescending(d => d.CurrentCount)
            .ToList();

        // Offices in the governorate with no district on record: shown as one bucket, not spread over a guess.
        if (counts.TryGetValue(0, out var noDistrict))
            rows.Add(new FoundingOfficeDistrictDto(null, null, null, null, null, noDistrict));

        return new FoundingOfficeProvinceDetailDto(province, rows);
    }

    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    public async Task<PagedResult<FoundingOfficeListItemDto>> SearchAsync(FoundingOfficeFilter filter, CancellationToken ct = default)
    {
        var rows = from b in _db.FoundingOfficeBadges.AsNoTracking()
                   join a in _db.Agencies.AsNoTracking() on b.AgencyId equals a.Id
                   where !a.IsDeleted
                   select new { b, a };

        if (filter.Status is { } status)
            rows = rows.Where(r => r.b.Status == status);
        if (filter.Search is { } search)
        {
            var like = $"%{EscapeLike(search)}%";
            rows = rows.Where(r => EF.Functions.ILike(r.a.Name, like, LikeEscape));
        }
        if (filter.UnclassifiedOnly)
            rows = rows.Where(r => r.a.GovernorateId == null);
        else if (filter.GovernorateId is { } gid)
            rows = rows.Where(r => r.a.GovernorateId == gid);
        if (filter.DistrictId is { } did)
            rows = rows.Where(r => r.a.DistrictId == did);

        var total = await rows.CountAsync(ct);

        var ordered = filter.Sort switch
        {
            FoundingOfficeSort.GrantedAtAsc => rows.OrderBy(r => r.b.GrantedAt).ThenBy(r => r.a.Id),
            FoundingOfficeSort.NameAsc => rows.OrderBy(r => r.a.Name).ThenBy(r => r.a.Id),
            _ => rows.OrderByDescending(r => r.b.GrantedAt).ThenBy(r => r.a.Id),
        };

        var items = await ordered.SkipPage(filter.Page, filter.PageSize).Take(filter.PageSize)
            .Select(r => new FoundingOfficeListItemDto(
                r.a.Id, r.a.Slug, r.a.Name, r.a.LogoUrl,
                r.a.GovernorateId, r.a.DistrictId, r.a.City,
                r.a.IsActive, r.a.VerificationStatus,
                r.b.Status, r.b.GrantedAt, r.b.FirstGrantedAt, r.b.GrantedByUserId,
                _db.UserAccounts.Where(u => u.Id == r.b.GrantedByUserId)
                    .Select(u => u.DisplayName ?? (u.FirstName + " " + u.LastName)).FirstOrDefault() ?? string.Empty,
                r.b.GrantedGovernorateId, r.b.GrantCount, r.b.RevokedAt,
                _db.UserAccounts.Where(u => u.Id == r.b.RevokedByUserId)
                    .Select(u => u.DisplayName ?? (u.FirstName + " " + u.LastName)).FirstOrDefault(),
                r.b.RevocationReason))
            .ToListAsync(ct);

        return new PagedResult<FoundingOfficeListItemDto>
        {
            Items = items,
            TotalCount = total,
            Page = filter.Page,
            PageSize = filter.PageSize,
        };
    }

    public async Task<PagedResult<FoundingOfficeHistoryItemDto>> GetHistoryAsync(FoundingOfficeHistoryFilter filter, CancellationToken ct = default)
    {
        var events = _db.FoundingOfficeEvents.AsNoTracking().AsQueryable();
        if (filter.AgencyId is { } agencyId) events = events.Where(e => e.AgencyId == agencyId);
        if (filter.Type is { } type) events = events.Where(e => e.Type == type);
        if (filter.GovernorateId is { } gid) events = events.Where(e => e.GovernorateIdAtTime == gid);

        var total = await events.CountAsync(ct);

        var items = await (
                from e in events.OrderByDescending(e => e.CreatedAt).ThenBy(e => e.Id).SkipPage(filter.Page, filter.PageSize).Take(filter.PageSize)
                join a in _db.Agencies.AsNoTracking() on e.AgencyId equals a.Id
                join actor in _db.UserAccounts.AsNoTracking() on e.ActorUserId equals actor.Id
                orderby e.CreatedAt descending, e.Id
                select new FoundingOfficeHistoryItemDto(
                    e.Id, e.Type, e.AgencyId, a.Name, e.OfficeNameAtTime, e.ActorUserId,
                    actor.DisplayName ?? (actor.FirstName + " " + actor.LastName),
                    e.GovernorateIdAtTime, e.DistrictIdAtTime, e.Reason, e.CreatedAt))
            .ToListAsync(ct);

        return new PagedResult<FoundingOfficeHistoryItemDto>
        {
            Items = items,
            TotalCount = total,
            Page = filter.Page,
            PageSize = filter.PageSize,
        };
    }

    public async Task<FoundingOfficeEligibilityDto?> GetEligibilityAsync(Guid agencyId, CancellationToken ct = default)
    {
        var agency = await _db.Agencies.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agencyId && !a.IsDeleted, ct);
        if (agency is null) return null;

        var badgeStatus = await _db.FoundingOfficeBadges.AsNoTracking()
            .Where(b => b.AgencyId == agencyId).Select(b => (FoundingOfficeBadgeStatus?)b.Status).FirstOrDefaultAsync(ct);

        var blockers = FoundingOfficeEligibility.Blockers(agency);

        var provinceCount = 0;
        int? target = null;
        if (agency.GovernorateId is { } gid)
        {
            provinceCount = await ActiveHolders().CountAsync(h => h.GovernorateId == gid, ct);
            target = await _db.FoundingOfficeRegionalTargets.AsNoTracking()
                .Where(t => t.GovernorateId == gid).Select(t => t.TargetCount).FirstOrDefaultAsync(ct);
        }

        var wouldExceed = target is { } t && badgeStatus != FoundingOfficeBadgeStatus.Active && provinceCount + 1 > t;

        return new FoundingOfficeEligibilityDto(
            agency.Id, agency.Name, agency.Slug, agency.LogoUrl,
            agency.GovernorateId, agency.DistrictId, agency.City,
            agency.IsActive, agency.VerificationStatus, badgeStatus,
            blockers.Count == 0, blockers, agency.GovernorateId is not null,
            provinceCount, target, wouldExceed);
    }

    public Task<bool> IsFoundingOfficeAsync(Guid agencyId, CancellationToken ct = default)
        => _db.FoundingOfficeBadges.AsNoTracking()
            .AnyAsync(b => b.AgencyId == agencyId && b.Status == FoundingOfficeBadgeStatus.Active, ct);
}
