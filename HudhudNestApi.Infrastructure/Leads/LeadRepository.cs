using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Leads;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Leads;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Leads;

public sealed class LeadRepository : ILeadRepository
{
    private readonly AppDbContext _db;

    public LeadRepository(AppDbContext db) => _db = db;

    public Task<PublicLead?> GetByIdempotencyKeyAsync(string key, CancellationToken ct = default)
        => _db.PublicLeads.AsNoTracking().FirstOrDefaultAsync(l => l.IdempotencyKey == key, ct);

    public Task<PublicLead?> FindRecentDuplicateAsync(
        string phoneE164, LeadKind kind, Guid? propertyId, int? governorateId, DateTime since, CancellationToken ct = default)
        => _db.PublicLeads.AsNoTracking()
            .Where(l => l.PhoneE164 == phoneE164 && l.Kind == kind && l.CreatedAt >= since
                        && (propertyId != null ? l.PropertyId == propertyId : l.PropertyId == null && l.GovernorateId == governorateId))
            .OrderByDescending(l => l.CreatedAt)
            .FirstOrDefaultAsync(ct);

    public Task<int> CountByClientSinceAsync(string clientKeyHash, DateTime since, CancellationToken ct = default)
        => _db.PublicLeads.AsNoTracking().CountAsync(l => l.ClientKeyHash == clientKeyHash && l.CreatedAt >= since, ct);

    public Task<int> CountByPhoneSinceAsync(string phoneE164, DateTime since, CancellationToken ct = default)
        => _db.PublicLeads.AsNoTracking().CountAsync(l => l.PhoneE164 == phoneE164 && l.CreatedAt >= since, ct);

    public async Task<IReadOnlyList<Guid>> ListAdminIdsAsync(CancellationToken ct = default)
        => await (from user in _db.Users.AsNoTracking()
                  join userRole in _db.UserRoles.AsNoTracking() on user.Id equals userRole.UserId
                  join role in _db.Roles.AsNoTracking() on userRole.RoleId equals role.Id
                  join account in _db.UserAccounts.AsNoTracking() on user.Id equals account.Id
                  where role.Name == RoleNames.Admin && !account.IsDeleted
                  select user.Id).ToListAsync(ct);

    public Task<PublicLead?> GetByReferenceAsync(string referenceCode, CancellationToken ct = default)
        => _db.PublicLeads.AsNoTracking().FirstOrDefaultAsync(l => l.ReferenceCode == referenceCode, ct);

    public Task<PublicLead?> FindLeadAsync(Guid leadId, CancellationToken ct = default)
        => _db.PublicLeads.AsNoTracking().FirstOrDefaultAsync(l => l.Id == leadId, ct);

    public Task<bool> ReferenceExistsAsync(string referenceCode, CancellationToken ct = default)
        => _db.PublicLeads.AsNoTracking().AnyAsync(l => l.ReferenceCode == referenceCode, ct);

    public async Task<LeadPropertyInfo?> GetPropertyInfoAsync(Guid propertyId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var row = await _db.Properties.AsNoTracking()
            .Where(p => p.Id == propertyId && !p.IsDeleted)
            .Select(p => new
            {
                p.Id,
                p.Title,
                p.AgencyId,
                p.OwnerId,
                p.ListingType,
                p.Status,
                p.IsPublished,
                p.ExpiresAt,
                p.GovernorateId,
                p.DistrictId,
                p.NeighborhoodId,
                p.PropertyTypeId,
                p.CurrencyCode,
            })
            .FirstOrDefaultAsync(ct);
        if (row is null) return null;

        // "On the market" follows the same rule as the public listing: published, available, not expired.
        var onMarket = row.IsPublished && row.Status == PropertyStatus.Available && (row.ExpiresAt == null || row.ExpiresAt > now);
        return new LeadPropertyInfo(
            row.Id, row.Title, row.AgencyId, onMarket,
            row.ListingType is ListingType.ForSale or ListingType.ForRentAndSale,
            row.ListingType is ListingType.ForRent or ListingType.ForRentAndSale,
            row.GovernorateId, row.DistrictId, row.NeighborhoodId, row.PropertyTypeId, row.CurrencyCode, row.OwnerId);
    }

    public async Task<bool> IsPlaceChainValidAsync(int governorateId, int? districtId, int? neighborhoodId, CancellationToken ct = default)
    {
        if (!await _db.Governorates.AsNoTracking().AnyAsync(g => g.Id == governorateId, ct)) return false;
        if (districtId is { } d
            && !await _db.Districts.AsNoTracking().AnyAsync(x => x.Id == d && x.GovernorateId == governorateId, ct)) return false;
        if (neighborhoodId is { } n)
        {
            if (districtId is not { } dd) return false;
            if (!await _db.Neighborhoods.AsNoTracking().AnyAsync(x => x.Id == n && x.DistrictId == dd, ct)) return false;
        }
        return true;
    }

    public Task<bool> DistrictBelongsToGovernorateAsync(int districtId, int governorateId, CancellationToken ct = default)
        => _db.Districts.AsNoTracking().AnyAsync(x => x.Id == districtId && x.GovernorateId == governorateId, ct);

    public Task<bool> PropertyTypeExistsAsync(int propertyTypeId, CancellationToken ct = default)
        => _db.PropertyTypes.AsNoTracking().AnyAsync(t => t.Id == propertyTypeId, ct);

    public async Task AddLeadAsync(PublicLead lead, CancellationToken ct = default) => await _db.PublicLeads.AddAsync(lead, ct);

    public async Task AddAssignmentAsync(LeadAssignment assignment, CancellationToken ct = default)
        => await _db.LeadAssignments.AddAsync(assignment, ct);

    public Task<PublicLead?> GetLeadForUpdateAsync(Guid leadId, CancellationToken ct = default)
        => _db.PublicLeads.FirstOrDefaultAsync(l => l.Id == leadId, ct);

    public async Task<IReadOnlyList<Guid>> GetAssignedAgencyIdsAsync(Guid leadId, CancellationToken ct = default)
        => await _db.LeadAssignments.AsNoTracking().Where(a => a.LeadId == leadId).Select(a => a.AgencyId).ToListAsync(ct);

    public Task<LeadAssignment?> GetAssignmentOfAgencyForUpdateAsync(Guid assignmentId, Guid agencyId, CancellationToken ct = default)
        => _db.LeadAssignments.FirstOrDefaultAsync(a => a.Id == assignmentId && a.AgencyId == agencyId, ct);

    public Task<LeadAssignment?> GetAssignmentForUpdateAsync(Guid assignmentId, CancellationToken ct = default)
        => _db.LeadAssignments.FirstOrDefaultAsync(a => a.Id == assignmentId, ct);

    public async Task AddNoteAsync(LeadAssignmentNote note, CancellationToken ct = default) => await _db.LeadAssignmentNotes.AddAsync(note, ct);

    public async Task AddStatusEventAsync(LeadStatusEvent statusEvent, CancellationToken ct = default)
        => await _db.LeadStatusEvents.AddAsync(statusEvent, ct);

    public async Task<IReadOnlyList<Guid>> GetEscalationCandidateIdsAsync(
        DateTime createdAfter, DateTime checkedBefore, int maxRounds, int take, CancellationToken ct = default)
        => await _db.PublicLeads.AsNoTracking()
            .Where(l => l.PersonalDataErasedAt == null && l.CreatedAt >= createdAfter
                        && l.ClosedAt == null
                        && (l.EscalationCheckedAt == null || l.EscalationCheckedAt < checkedBefore)
                        && !_db.LeadAssignments.Any(a => a.LeadId == l.Id && (a.FirstContactedAt != null || a.Status == LeadAssignmentStatus.Completed))
                        && ((l.EscalationRounds < maxRounds && !_db.LeadAssignments.Any(a => a.LeadId == l.Id && a.ViewedAt != null))
                            || l.UnhandledSince == null || l.ResponseTargetBreachedAt == null || l.CustomerFollowUpNoticeAt == null))
            .OrderBy(l => l.EscalationCheckedAt == null ? 0 : 1)
            .ThenBy(l => l.EscalationCheckedAt)
            .ThenBy(l => l.CreatedAt)
            .Select(l => l.Id)
            .Take(take)
            .ToListAsync(ct);

    public async Task AddLifecycleEventAsync(LeadLifecycleEvent lifecycleEvent, CancellationToken ct = default)
        => await _db.LeadLifecycleEvents.AddAsync(lifecycleEvent, ct);

    public async Task<IReadOnlyList<Guid>> GetRecentLifecycleLeadIdsAsync(DateTime since, int take, CancellationToken ct = default)
        => await _db.PublicLeads.AsNoTracking()
            .Where(l => l.PersonalDataErasedAt == null && ((l.CompletionReportedAt != null && l.CompletionReportedAt >= since) || (l.ClosedAt != null && l.ClosedAt >= since)))
            .OrderByDescending(l => l.UpdatedAt).Select(l => l.Id).Take(take).ToListAsync(ct);

    public async Task<LeadCustomerNoticeStats> GetCustomerNoticeStatsAsync(Guid leadId, string kind, CancellationToken ct = default)
    {
        var rows = await _db.LeadLifecycleEvents.AsNoTracking()
            .Where(e => e.LeadId == leadId && e.Reason == kind
                        && (e.EventType == LeadLifecycleEventType.CustomerNoticeSent || e.EventType == LeadLifecycleEventType.CustomerNoticeFailed))
            .Select(e => new { e.EventType, e.CreatedAt }).ToListAsync(ct);
        var failed = rows.Where(r => r.EventType == LeadLifecycleEventType.CustomerNoticeFailed).ToList();
        return new LeadCustomerNoticeStats(
            rows.Count(r => r.EventType == LeadLifecycleEventType.CustomerNoticeSent), failed.Count,
            failed.Count == 0 ? null : failed.Max(r => r.CreatedAt));
    }

    public Task<bool> HasRecentLifecycleEventAsync(Guid leadId, LeadLifecycleEventType type, DateTime since, CancellationToken ct = default)
        => _db.LeadLifecycleEvents.AsNoTracking().AnyAsync(e => e.LeadId == leadId && e.EventType == type && e.CreatedAt >= since, ct);

    public async Task<IReadOnlyList<LeadAssignment>> GetAssignmentsOfLeadForUpdateAsync(Guid leadId, CancellationToken ct = default)
        => await _db.LeadAssignments.Where(a => a.LeadId == leadId).OrderBy(a => a.Round).ThenBy(a => a.Rank).ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> GetGraceExpiredLeadIdsAsync(DateTime utcNow, int take, CancellationToken ct = default)
        => await _db.PublicLeads.AsNoTracking()
            .Where(l => l.ClosedAt == null && l.GraceEndsAt != null && l.GraceEndsAt <= utcNow)
            .OrderBy(l => l.GraceEndsAt).Select(l => l.Id).Take(take).ToListAsync(ct);

    public async Task<IReadOnlyList<Guid>> GetCompletedWithoutGraceLeadIdsAsync(int take, CancellationToken ct = default)
        => await _db.PublicLeads.AsNoTracking()
            .Where(l => l.ClosedAt == null && l.GraceEndsAt == null && l.CompletionDisputedAt == null && l.CustomerConfirmedCompletionAt == null
                        && l.PersonalDataErasedAt == null
                        && _db.LeadAssignments.Any(a => a.LeadId == l.Id && a.Status == LeadAssignmentStatus.Completed))
            .OrderBy(l => l.CreatedAt).Select(l => l.Id).Take(take).ToListAsync(ct);

    public async Task<LeadOfficeContact?> GetAssignmentContactAsync(Guid assignmentId, CancellationToken ct = default)
        => await (from a in _db.LeadAssignments.AsNoTracking()
                  join g in _db.Agencies.AsNoTracking() on a.AgencyId equals g.Id
                  where a.Id == assignmentId
                  select new LeadOfficeContact(a.Id, g.Id, g.OwnerUserId, g.LeadNotifyMode))
            .FirstOrDefaultAsync(ct);

    public async Task<LeadEscalationFacts> GetEscalationFactsAsync(Guid leadId, CancellationToken ct = default)
    {
        var row = await _db.LeadAssignments.AsNoTracking().Where(a => a.LeadId == leadId)
            .GroupBy(a => 1)
            .Select(g => new
            {
                Total = g.Count(),
                Viewed = g.Any(a => a.ViewedAt != null),
                Contacted = g.Any(a => a.FirstContactedAt != null),
                Completed = g.Any(a => a.Status == LeadAssignmentStatus.Completed),
            })
            .FirstOrDefaultAsync(ct);
        return row is null ? new LeadEscalationFacts(0, false, false, false) : new LeadEscalationFacts(row.Total, row.Viewed, row.Contacted, row.Completed);
    }

    public async Task<LeadRecipients> GetNotificationRecipientsAsync(
        Guid agencyId, Guid ownerUserId, LeadNotifyMode mode, int cap, CancellationToken ct = default)
    {
        cap = Math.Max(1, cap);
        var now = DateTimeOffset.UtcNow;

        // A usable account: not deleted, not administratively banned, not locked out right now.
        var usable = from account in _db.UserAccounts.AsNoTracking()
                     join user in _db.Users.AsNoTracking() on account.Id equals user.Id
                     where !account.IsDeleted && !user.IsBanned && (user.LockoutEnd == null || user.LockoutEnd <= now)
                     select new { account.Id, account.AgencyId, account.AgencyJoinedAt };

        var query = mode == LeadNotifyMode.OwnerOnly
            ? usable.Where(u => u.Id == ownerUserId)
            : usable.Where(u => u.Id == ownerUserId || u.AgencyId == agencyId);

        var rows = await query.ToListAsync(ct);
        var ordered = rows
            .OrderBy(u => u.Id == ownerUserId ? 0 : 1)
            .ThenBy(u => u.AgencyJoinedAt ?? DateTime.MaxValue)
            .ThenBy(u => u.Id)
            .Select(u => u.Id)
            .ToList();
        return new LeadRecipients(ordered.Take(cap).ToList(), ordered.Count);
    }

    public async Task<IReadOnlyList<LeadNotificationTarget>> GetUnnotifiedAsync(
        Guid? leadId, int maxAttempts, DateTime createdBefore, int take, CancellationToken ct = default)
        => await (from a in _db.LeadAssignments.AsNoTracking()
                  join l in _db.PublicLeads.AsNoTracking() on a.LeadId equals l.Id
                  join g in _db.Agencies.AsNoTracking() on a.AgencyId equals g.Id
                  where a.NotifiedAt == null && a.NotifyAttempts < maxAttempts && a.CreatedAt < createdBefore
                        && (leadId == null || a.LeadId == leadId)
                  orderby a.CreatedAt
                  select new LeadNotificationTarget(a.Id, l.Id, g.Id, g.Name, g.OwnerUserId, l.ReferenceCode, l.Kind, a.NotifyAttempts, g.LeadNotifyMode))
            .Take(take)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<AgencyCoverageArea>> GetCoverageAreasAsync(Guid agencyId, CancellationToken ct = default)
        => await _db.AgencyCoverageAreas.AsNoTracking().Where(a => a.AgencyId == agencyId)
            .OrderBy(a => a.GovernorateId).ThenBy(a => a.DistrictId).ToListAsync(ct);

    public async Task AddCoverageAreaAsync(AgencyCoverageArea area, CancellationToken ct = default)
        => await _db.AgencyCoverageAreas.AddAsync(area, ct);

    public Task<AgencyCoverageArea?> GetCoverageAreaAsync(Guid agencyId, Guid areaId, CancellationToken ct = default)
        => _db.AgencyCoverageAreas.FirstOrDefaultAsync(a => a.Id == areaId && a.AgencyId == agencyId, ct);

    public void RemoveCoverageArea(AgencyCoverageArea area) => _db.AgencyCoverageAreas.Remove(area);
}
