using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Leads;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Leads;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Leads;

/// <summary>
/// Untracked projections for the office inbox and the administrator pages. Every office query is filtered by the agency
/// id the server resolved, so an assignment of another office is simply not found.
/// </summary>
public sealed class LeadReader : ILeadReader
{
    private const string LikeEscape = "\\";

    private readonly AppDbContext _db;
    private readonly IOptions<LeadOptions> _options;

    public LeadReader(AppDbContext db, IOptions<LeadOptions> options)
    {
        _db = db;
        _options = options;
    }

    // ── Office ───────────────────────────────────────────────────────────

    public async Task<PagedResult<OfficeLeadListItemDto>> ListForOfficeAsync(Guid agencyId, OfficeLeadFilter f, CancellationToken ct = default)
    {
        var q = from a in _db.LeadAssignments.AsNoTracking()
                join l in _db.PublicLeads.AsNoTracking() on a.LeadId equals l.Id
                where a.AgencyId == agencyId
                select new { a, l };

        if (f.Status is { } status) q = q.Where(x => x.a.Status == status);
        if (f.Kind is { } kind) q = q.Where(x => x.l.Kind == kind);
        if (f.GovernorateId is { } g) q = q.Where(x => x.l.GovernorateId == g);
        if (f.DistrictId is { } d) q = q.Where(x => x.l.DistrictId == d);
        if (f.NeighborhoodId is { } n) q = q.Where(x => x.l.NeighborhoodId == n);
        if (f.FromUtc is { } from) q = q.Where(x => x.a.CreatedAt >= from);
        if (f.ToUtc is { } to) q = q.Where(x => x.a.CreatedAt < to);
        if (f.Search is { } search)
        {
            var like = $"%{EscapeLike(search)}%";
            q = q.Where(x => EF.Functions.ILike(x.l.ReferenceCode, like, LikeEscape)
                             || EF.Functions.ILike(x.l.FullName, like, LikeEscape)
                             || EF.Functions.ILike(x.l.PhoneE164, like, LikeEscape));
        }

        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(x => x.a.CreatedAt).ThenBy(x => x.a.Id)
            .Skip((f.Page - 1) * f.PageSize).Take(f.PageSize)
            .Select(x => new OfficeLeadListItemDto(
                x.a.Id, x.l.ReferenceCode, x.l.Kind, x.l.FullName, x.l.PreferredContact,
                x.l.GovernorateId, x.l.DistrictId, x.l.NeighborhoodId, x.l.BudgetMin, x.l.BudgetMax, x.l.CurrencyCode,
                x.a.Status, x.a.CreatedAt, x.l.PropertyId, x.l.PropertyTypeId,
                x.l.Details == null ? null : x.l.Details.Length > 160 ? x.l.Details.Substring(0, 160) : x.l.Details))
            .ToListAsync(ct);

        return new PagedResult<OfficeLeadListItemDto> { Items = items, TotalCount = total, Page = f.Page, PageSize = f.PageSize };
    }

    /// <summary>
    /// Counters. New/InProgress/Completed/ClosedNoResult are the current status. "Viewed" and "Contacted" are cumulative:
    /// every lead the office ever opened / reached out on, whatever its status is now.
    /// </summary>
    public async Task<OfficeLeadStatsDto> OfficeStatsAsync(Guid agencyId, CancellationToken ct = default)
    {
        var rows = await _db.LeadAssignments.AsNoTracking().Where(a => a.AgencyId == agencyId)
            .GroupBy(a => 1)
            .Select(g => new
            {
                Total = g.Count(),
                New = g.Count(a => a.Status == LeadAssignmentStatus.New),
                Viewed = g.Count(a => a.ViewedAt != null),
                Contacted = g.Count(a => a.FirstContactedAt != null),
                InProgress = g.Count(a => a.Status == LeadAssignmentStatus.InProgress),
                Completed = g.Count(a => a.Status == LeadAssignmentStatus.Completed),
                Closed = g.Count(a => a.Status == LeadAssignmentStatus.ClosedNoResult),
            })
            .FirstOrDefaultAsync(ct);
        return rows is null
            ? new OfficeLeadStatsDto(0, 0, 0, 0, 0, 0, 0)
            : new OfficeLeadStatsDto(rows.Total, rows.New, rows.Viewed, rows.Contacted, rows.InProgress, rows.Completed, rows.Closed);
    }

    public async Task<PagedResult<MyPublicLeadDto>> MyLeadsAsync(Guid userId, int page, int pageSize, CancellationToken ct = default)
    {
        // The only filter that decides ownership is the user id taken from the token by the caller.
        var q = _db.PublicLeads.AsNoTracking().Where(l => l.UserId == userId);
        var total = await q.CountAsync(ct);
        var rows = await q.OrderByDescending(l => l.CreatedAt).ThenBy(l => l.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(l => new
            {
                Lead = l,
                Viewed = _db.LeadAssignments.Any(a => a.LeadId == l.Id && a.ViewedAt != null),
                Contacted = _db.LeadAssignments.Any(a => a.LeadId == l.Id && a.FirstContactedAt != null),
                Completed = _db.LeadAssignments.Any(a => a.LeadId == l.Id && a.Status == LeadAssignmentStatus.Completed),
            })
            .ToListAsync(ct);

        var items = rows.Select(r => new MyPublicLeadDto(
            r.Lead.Id, r.Lead.ReferenceCode, r.Lead.Kind, r.Lead.CreatedAt, LeadLifecycle.Compute(r.Lead, r.Viewed, r.Contacted),
            r.Lead.GraceEndsAt, r.Lead.ClosedAt, LeadLifecycle.AllowedCustomerActions(r.Lead, r.Contacted, r.Completed),
            r.Lead.CustomerFollowUpNoticeAt != null)).ToList();
        return new PagedResult<MyPublicLeadDto> { Items = items, TotalCount = total, Page = page, PageSize = pageSize };
    }

    public async Task<OfficeLeadDetailDto?> OfficeDetailAsync(Guid agencyId, Guid assignmentId, CancellationToken ct = default)
    {
        var row = await (from a in _db.LeadAssignments.AsNoTracking()
                         join l in _db.PublicLeads.AsNoTracking() on a.LeadId equals l.Id
                         where a.Id == assignmentId && a.AgencyId == agencyId
                         select new { a, l }).FirstOrDefaultAsync(ct);
        if (row is null) return null;

        var others = await _db.LeadAssignments.AsNoTracking().CountAsync(x => x.LeadId == row.l.Id && x.AgencyId != agencyId, ct);

        LeadPropertyRefDto? property = null;
        if (row.l.PropertyId is { } pid)
        {
            property = await _db.Properties.AsNoTracking().Where(p => p.Id == pid)
                .Select(p => new LeadPropertyRefDto(p.Id, p.Title)).FirstOrDefaultAsync(ct);
        }

        // Notes of this assignment only: the assignment id is already proven to belong to this office.
        var notes = await _db.LeadAssignmentNotes.AsNoTracking().Where(n => n.AssignmentId == assignmentId)
            .OrderByDescending(n => n.CreatedAt).ToListAsync(ct);
        var history = await _db.LeadStatusEvents.AsNoTracking().Where(e => e.AssignmentId == assignmentId)
            .OrderBy(e => e.CreatedAt).ToListAsync(ct);

        var l2 = row.l;
        var a2 = row.a;
        return new OfficeLeadDetailDto(
            a2.Id, l2.ReferenceCode, l2.Kind, l2.FullName, l2.PhoneE164, l2.PreferredContact, l2.Email, l2.ContactTime,
            l2.GovernorateId, l2.DistrictId, l2.NeighborhoodId, l2.PropertyTypeId, l2.BudgetMin, l2.BudgetMax, l2.CurrencyCode,
            l2.Details, l2.PersonsCount, l2.RentMonths, a2.Status, a2.LastOutcome, a2.CreatedAt, a2.ViewedAt, a2.FirstContactedAt,
            property, others, l2.UserId != null,
            notes.Select(n => new OfficeLeadNoteDto(n.Id, n.Text, n.Outcome, n.CreatedAt, true)).ToList(),
            history.Select(e => new OfficeLeadHistoryDto(e.FromStatus, e.ToStatus, e.Outcome, e.CreatedAt)).ToList(),
            l2.PersonalDataErasedAt != null,
            LeadClosed: l2.ClosedAt != null || a2.Status == LeadAssignmentStatus.LeadClosed,
            // Another office reported completion and the customer has not answered yet. No office is named.
            MaybeCompletedElsewhere: l2.ClosedAt == null && l2.GraceEndsAt != null && a2.Status != LeadAssignmentStatus.Completed,
            AwaitingCustomerConfirmation: l2.ClosedAt == null && l2.GraceEndsAt != null && a2.Status == LeadAssignmentStatus.Completed);
    }

    // ── Admin ────────────────────────────────────────────────────────────

    public async Task<PagedResult<AdminLeadListItemDto>> ListForAdminAsync(AdminLeadFilter f, DateTime nowUtc, CancellationToken ct = default)
    {
        var q = _db.PublicLeads.AsNoTracking().AsQueryable();
        if (f.Reference is { } reference)
        {
            var like = $"%{EscapeLike(reference)}%";
            q = q.Where(l => EF.Functions.ILike(l.ReferenceCode, like, LikeEscape));
        }
        if (f.Kind is { } kind) q = q.Where(l => l.Kind == kind);
        if (f.Status is { } status) q = q.Where(l => l.Status == status);
        if (f.GovernorateId is { } g) q = q.Where(l => l.GovernorateId == g);
        if (f.DistrictId is { } d) q = q.Where(l => l.DistrictId == d);
        if (f.NeighborhoodId is { } n) q = q.Where(l => l.NeighborhoodId == n);
        if (f.AccountOnly is { } accountOnly) q = q.Where(l => (l.UserId != null) == accountOnly);
        if (f.FromUtc is { } from) q = q.Where(l => l.CreatedAt >= from);
        if (f.ToUtc is { } to) q = q.Where(l => l.CreatedAt < to);

        // Unhandled = the escalation job flagged it (no office reported contact within the working-day threshold) and
        // nobody has reported contact since.
        if (f.Unhandled)
            q = q.Where(l => l.UnhandledSince != null && l.PersonalDataErasedAt == null
                             && !_db.LeadAssignments.Any(a => a.LeadId == l.Id && a.FirstContactedAt != null));

        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(l => l.CreatedAt).ThenBy(l => l.Id)
            .Skip((f.Page - 1) * f.PageSize).Take(f.PageSize)
            .Select(l => new
            {
                l.ClosedAt,
                l.ClosedReason,
                l.CustomerOutcome,
                l.CustomerConfirmedCompletionAt,
                l.GraceEndsAt,
                l.CustomerConfirmedContactAt,
                Item = new AdminLeadListItemDto(
                l.Id, l.ReferenceCode, l.Kind, l.FullName, l.PhoneE164, l.GovernorateId, l.DistrictId, l.NeighborhoodId,
                l.Status, l.UserId != null, l.CreatedAt,
                _db.LeadAssignments.Count(a => a.LeadId == l.Id),
                _db.LeadAssignments.Count(a => a.LeadId == l.Id && a.ViewedAt != null),
                _db.LeadAssignments.Count(a => a.LeadId == l.Id && a.FirstContactedAt != null),
                l.DistributionRounds,
                l.UnhandledSince != null && l.PersonalDataErasedAt == null
                    && !_db.LeadAssignments.Any(a => a.LeadId == l.Id && a.FirstContactedAt != null),
                l.PersonalDataErasedAt != null,
                l.ResponseTargetBreachedAt != null && !_db.LeadAssignments.Any(a => a.LeadId == l.Id && a.FirstContactedAt != null),
                l.ResponseTargetAt,
                l.EscalationRounds,
                l.LastEscalationOutcome)
            })
            .ToListAsync(ct);

        // The state is derived (never stored), from the same function the customer and the office views use.
        var mapped = items.Select(x => x.Item with
        {
            LifecycleState = LeadLifecycle.Compute(
                x.ClosedAt, x.ClosedReason, x.CustomerOutcome, x.CustomerConfirmedCompletionAt, x.GraceEndsAt,
                x.CustomerConfirmedContactAt, x.Item.ViewedCount > 0, x.Item.ContactedCount > 0)
        }).ToList();

        return new PagedResult<AdminLeadListItemDto> { Items = mapped, TotalCount = total, Page = f.Page, PageSize = f.PageSize };
    }

    /// <summary>The administrator sees who received the lead and how each office handled it, never the offices' private notes.</summary>
    public async Task<AdminLeadDetailDto?> AdminDetailAsync(Guid leadId, CancellationToken ct = default)
    {
        var l = await _db.PublicLeads.AsNoTracking().FirstOrDefaultAsync(x => x.Id == leadId, ct);
        if (l is null) return null;

        var offices = await (from a in _db.LeadAssignments.AsNoTracking()
                             join g in _db.Agencies.AsNoTracking() on a.AgencyId equals g.Id
                             where a.LeadId == leadId
                             orderby a.Round, a.Rank
                             select new AdminLeadOfficeDto(
                                 a.Id, g.Id, g.Name, a.Status, a.MatchLevel, a.Rank, a.Round, a.CreatedAt, a.ViewedAt,
                                 a.FirstContactedAt, a.NotifiedAt, a.NotifyAttempts, a.NotifyLastError))
            .ToListAsync(ct);

        LeadPropertyRefDto? property = null;
        if (l.PropertyId is { } pid)
        {
            property = await _db.Properties.AsNoTracking().Where(p => p.Id == pid)
                .Select(p => new LeadPropertyRefDto(p.Id, p.Title)).FirstOrDefaultAsync(ct);
        }

        var events = await _db.LeadLifecycleEvents.AsNoTracking().Where(e => e.LeadId == leadId)
            .OrderBy(e => e.CreatedAt).ThenBy(e => e.Id)
            .Select(e => new AdminLeadEventDto(e.EventType, e.Source, e.ActorUserId, e.AgencyId, e.FromState, e.ToState, e.Reason, e.CreatedAt))
            .Take(200).ToListAsync(ct);
        var state = LeadLifecycle.Compute(l, offices.Any(o => o.ViewedAt != null), offices.Any(o => o.FirstContactedAt != null));

        return new AdminLeadDetailDto(
            l.Id, l.ReferenceCode, l.Kind, l.FullName, l.PhoneE164, l.PreferredContact, l.Email, l.ContactTime,
            l.GovernorateId, l.DistrictId, l.NeighborhoodId, l.PropertyTypeId, l.BudgetMin, l.BudgetMax, l.CurrencyCode,
            l.Details, l.PersonsCount, l.RentMonths, l.Status, l.UserId != null, l.MarketingConsent, l.CreatedAt,
            l.DistributedAt, l.DistributionRounds, property, offices,
            l.PersonalDataErasedAt != null, l.PrivacyPolicyVersion, l.MarketingConsentWithdrawnAt,
            l.UnhandledSince, l.ResponseTargetAt, l.ResponseTargetBreachedAt, l.EscalationRounds, l.LastEscalatedAt,
            l.LastEscalationOutcome, l.CustomerFollowUpNoticeAt,
            state, l.ClosedAt, l.ClosedReason, l.CustomerOutcome, l.GraceEndsAt, l.CompletionReportedAt,
            l.CustomerConfirmedContactAt, l.CustomerConfirmedCompletionAt, l.CompletionDisputedAt, l.ReopenCount, events);
    }

    public async Task<AdminLeadStatsDto> AdminStatsAsync(int days, DateTime nowUtc, CancellationToken ct = default)
    {
        var since = nowUtc.AddDays(-days);

        var leads = _db.PublicLeads.AsNoTracking().Where(l => l.CreatedAt >= since);
        var lead = await leads.GroupBy(l => 1).Select(g => new
        {
            Total = g.Count(),
            Buy = g.Count(l => l.Kind == LeadKind.Buy),
            Rent = g.Count(l => l.Kind == LeadKind.Rent),
            Account = g.Count(l => l.UserId != null),
            NoOffice = g.Count(l => l.Status == LeadStatus.NoEligibleOffice),
        }).FirstOrDefaultAsync(ct);

        var unhandled = await leads.CountAsync(l => l.UnhandledSince != null && l.PersonalDataErasedAt == null
            && !_db.LeadAssignments.Any(a => a.LeadId == l.Id && a.FirstContactedAt != null), ct);

        var assignments = _db.LeadAssignments.AsNoTracking().Where(a => a.CreatedAt >= since);
        var asg = await assignments.GroupBy(a => 1).Select(g => new
        {
            Total = g.Count(),
            Viewed = g.Count(a => a.ViewedAt != null),
            Contacted = g.Count(a => a.FirstContactedAt != null),
            Completed = g.Count(a => a.Status == LeadAssignmentStatus.Completed),
        }).FirstOrDefaultAsync(ct);

        var avgMinutes = await assignments.Where(a => a.FirstContactedAt != null)
            .Select(a => (double?)(a.FirstContactedAt!.Value - a.CreatedAt).TotalMinutes).AverageAsync(ct);

        var byGovRows = await leads.GroupBy(l => l.GovernorateId)
            .Select(g => new { Gov = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count).Take(20).ToListAsync(ct);
        var byGov = byGovRows.Select(x => new AdminLeadCountByPlaceDto(x.Gov, x.Count)).ToList();

        var total = asg?.Total ?? 0;
        return new AdminLeadStatsDto(
            days, lead?.Total ?? 0, lead?.Buy ?? 0, lead?.Rent ?? 0, lead?.Account ?? 0, (lead?.Total ?? 0) - (lead?.Account ?? 0),
            lead?.NoOffice ?? 0, unhandled, total, asg?.Viewed ?? 0, asg?.Contacted ?? 0, asg?.Completed ?? 0,
            total == 0 ? 0 : Math.Round((double)(asg!.Viewed) / total, 4),
            total == 0 ? 0 : Math.Round((double)(asg!.Contacted) / total, 4),
            avgMinutes is null ? null : Math.Round(avgMinutes.Value, 1), byGov);
    }

    public async Task<PagedResult<AdminOfficeLeadPerformanceDto>> AdminOfficesAsync(
        string? search, bool blockedOnly, int page, int pageSize, CancellationToken ct = default)
    {
        var q = _db.Agencies.AsNoTracking().Where(a => a.IsActive || a.LeadsBlockedAt != null);
        if (blockedOnly) q = q.Where(a => a.LeadsBlockedAt != null);
        if (search is not null)
        {
            var like = $"%{EscapeLike(search)}%";
            q = q.Where(a => EF.Functions.ILike(a.Name, like, LikeEscape));
        }

        var total = await q.CountAsync(ct);
        var nowOffset = DateTimeOffset.UtcNow;
        var cap = Math.Max(1, _options.Value.MaxNotifyRecipientsPerOffice);
        var rows = await q.OrderByDescending(a => _db.LeadAssignments.Count(x => x.AgencyId == a.Id)).ThenBy(a => a.Name)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(a => new
            {
                a.Id,
                a.Name,
                a.GovernorateId,
                a.LeadsBlockedAt,
                a.LeadsBlockedReason,
                a.AcceptsBuyLeads,
                a.AcceptsRentLeads,
                a.LeadNotifyMode,
                // People who would get a notice: not deleted, not banned, not locked (the owner is a member of the office too).
                Eligible = _db.UserAccounts.Count(u => u.AgencyId == a.Id && !u.IsDeleted
                    && !_db.Users.Any(x => x.Id == u.Id && (x.IsBanned || (x.LockoutEnd != null && x.LockoutEnd > nowOffset)))),
                Assigned = _db.LeadAssignments.Count(x => x.AgencyId == a.Id),
                Viewed = _db.LeadAssignments.Count(x => x.AgencyId == a.Id && x.ViewedAt != null),
                Contacted = _db.LeadAssignments.Count(x => x.AgencyId == a.Id && x.FirstContactedAt != null),
                Completed = _db.LeadAssignments.Count(x => x.AgencyId == a.Id && x.Status == LeadAssignmentStatus.Completed),
                Avg = _db.LeadAssignments.Where(x => x.AgencyId == a.Id && x.FirstContactedAt != null)
                    .Average(x => (double?)(x.FirstContactedAt!.Value - x.CreatedAt).TotalMinutes),
            })
            .ToListAsync(ct);

        var items = rows.Select(r => new AdminOfficeLeadPerformanceDto(
            r.Id, r.Name, r.GovernorateId, r.Assigned, r.Viewed, r.Contacted, r.Completed,
            r.Assigned == 0 ? 0 : Math.Round((double)r.Contacted / r.Assigned, 4),
            r.Avg is null ? null : Math.Round(r.Avg.Value, 1),
            r.LeadsBlockedAt != null, r.LeadsBlockedReason, r.LeadsBlockedAt, r.AcceptsBuyLeads, r.AcceptsRentLeads,
            r.LeadNotifyMode, r.Eligible, r.LeadNotifyMode == LeadNotifyMode.AllAuthorizedMembers && r.Eligible > cap)).ToList();

        return new PagedResult<AdminOfficeLeadPerformanceDto> { Items = items, TotalCount = total, Page = page, PageSize = pageSize };
    }

    public async Task<LeadChannelCounts> AdminChannelCountsAsync(int maxAttempts, DateTime nowUtc, CancellationToken ct = default)
    {
        var agencies = _db.Agencies.AsNoTracking();
        var officesTotal = await agencies.CountAsync(ct);
        var ownerOnly = await agencies.CountAsync(a => a.LeadNotifyMode == LeadNotifyMode.OwnerOnly, ct);
        var withDevice = await agencies.CountAsync(a => _db.DeviceTokens.Any(d => d.UserId == a.OwnerUserId)
            || _db.UserAccounts.Any(u => u.AgencyId == a.Id && !u.IsDeleted && _db.DeviceTokens.Any(d => d.UserId == u.Id)), ct);
        var devices = await _db.DeviceTokens.AsNoTracking().CountAsync(ct);

        var pending = _db.LeadAssignments.AsNoTracking().Where(a => a.NotifiedAt == null);
        var unnotified = await pending.CountAsync(ct);
        var stuck = await pending.CountAsync(a => a.NotifyAttempts >= maxAttempts, ct);
        var oldest = await pending.MinAsync(a => (DateTime?)a.CreatedAt, ct);

        var since = nowUtc.AddDays(-30);
        var failedNotices = await _db.LeadLifecycleEvents.AsNoTracking()
            .CountAsync(e => e.EventType == LeadLifecycleEventType.CustomerNoticeFailed && e.CreatedAt >= since, ct);

        return new LeadChannelCounts(
            officesTotal, ownerOnly, officesTotal - ownerOnly, withDevice, devices, unnotified, stuck, oldest, failedNotices);
    }

    /// <summary>The most requests one metrics call reads. A period with more is cut at the newest ones and the page says so by its count.</summary>
    private const int MetricsLeadCap = 20000;

    private sealed record MetricLead(
        Guid Id, DateTime CreatedAt, LeadKind Kind, int? GovernorateId, LeadStatus Status, DateTime? UnhandledSince,
        DateTime? ResponseTargetBreachedAt, int EscalationRounds, DateTime? ClosedAt, LeadClosedReason? ClosedReason,
        LeadCustomerOutcome? CustomerOutcome, DateTime? CompletionReportedAt, DateTime? CompletionDisputedAt, int ReopenCount);

    private sealed record MetricAssignment(Guid LeadId, Guid AgencyId, DateTime? ViewedAt, DateTime? FirstContactedAt, LeadAssignmentStatus Status);

    public async Task<AdminLeadMetricsDto> AdminMetricsAsync(int days, DateTime nowUtc, CancellationToken ct = default)
    {
        var since = nowUtc.AddDays(-days);

        // Only the columns the numbers need: no name, phone, e-mail, details or tracking data ever leaves the database here.
        var leads = await _db.PublicLeads.AsNoTracking().Where(l => l.CreatedAt >= since)
            .OrderByDescending(l => l.CreatedAt).Take(MetricsLeadCap)
            .Select(l => new MetricLead(
                l.Id, l.CreatedAt, l.Kind, l.GovernorateId, l.Status, l.UnhandledSince, l.ResponseTargetBreachedAt, l.EscalationRounds,
                l.ClosedAt, l.ClosedReason, l.CustomerOutcome, l.CompletionReportedAt, l.CompletionDisputedAt, l.ReopenCount))
            .ToListAsync(ct);

        var ids = leads.Select(l => l.Id).ToList();
        var assignments = ids.Count == 0
            ? []
            : await _db.LeadAssignments.AsNoTracking().Where(a => ids.Contains(a.LeadId))
                .Select(a => new MetricAssignment(a.LeadId, a.AgencyId, a.ViewedAt, a.FirstContactedAt, a.Status))
                .ToListAsync(ct);
        var byLead = assignments.ToLookup(a => a.LeadId);
        var leadById = leads.ToDictionary(l => l.Id);

        static double? Avg(IEnumerable<double> values) { var list = values.ToList(); return list.Count == 0 ? null : Math.Round(list.Average(), 1); }

        AdminLeadMetricsRowDto LeadRow(string key, int? gov, IReadOnlyCollection<MetricLead> rows)
        {
            int Count(Func<MetricLead, bool> f) => rows.Count(f);
            bool Contacted(MetricLead l) => byLead[l.Id].Any(a => a.FirstContactedAt != null);
            return new AdminLeadMetricsRowDto(
                key, gov, null, null, rows.Count, Count(Contacted), Count(l => l.ResponseTargetBreachedAt != null),
                Count(l => l.UnhandledSince != null && !Contacted(l)), Count(l => l.EscalationRounds > 0),
                Count(l => l.CompletionReportedAt != null),
                Count(l => l.CustomerOutcome == LeadCustomerOutcome.AgreedWithOffice && l.CompletionReportedAt != null),
                Count(l => l.ClosedReason == LeadClosedReason.GraceExpired), Count(l => l.CustomerOutcome == LeadCustomerOutcome.NoLongerNeeded),
                Count(l => l.ClosedReason == LeadClosedReason.Admin), Count(l => l.CompletionDisputedAt != null), Count(l => l.ReopenCount > 0),
                Count(l => l.ClosedAt == null),
                null, null);
        }

        // Averages are per request: minutes from the request to the earliest view / first contact by any office.
        double? AvgView(IEnumerable<MetricLead> rows) => Avg(rows.Select(l => (l, t: byLead[l.Id].Where(a => a.ViewedAt != null).Select(a => a.ViewedAt!.Value).DefaultIfEmpty().Min()))
            .Where(x => x.t != default).Select(x => Math.Max(0, (x.t - x.l.CreatedAt).TotalMinutes)));
        double? AvgContact(IEnumerable<MetricLead> rows) => Avg(rows.Select(l => (l, t: byLead[l.Id].Where(a => a.FirstContactedAt != null).Select(a => a.FirstContactedAt!.Value).DefaultIfEmpty().Min()))
            .Where(x => x.t != default).Select(x => Math.Max(0, (x.t - x.l.CreatedAt).TotalMinutes)));

        AdminLeadMetricsRowDto WithAverages(AdminLeadMetricsRowDto row, IReadOnlyCollection<MetricLead> rows)
            => row with { AvgFirstViewMinutes = AvgView(rows), AvgFirstContactMinutes = AvgContact(rows) };

        AdminLeadMetricsRowDto Build(string key, int? gov, IReadOnlyCollection<MetricLead> rows) => WithAverages(LeadRow(key, gov, rows), rows);

        var overall = Build("all", null, leads);
        var byKind = leads.GroupBy(l => l.Kind).OrderBy(g => g.Key).Select(g => Build(g.Key.ToString(), null, g.ToList())).ToList();
        var byGov = leads.GroupBy(l => l.GovernorateId).OrderByDescending(g => g.Count()).Take(30)
            .Select(g => Build(g.Key?.ToString() ?? "none", g.Key, g.ToList())).ToList();

        // Office rows: contact facts belong to the office's own copy; request facts belong to the request it held. When two offices
        // both reported completion the customer's "agreed" cannot be assigned to one of them, so it is counted for neither.
        var officeGroups = assignments.GroupBy(a => a.AgencyId).OrderByDescending(g => g.Count()).Take(50).ToList();
        var names = await _db.Agencies.AsNoTracking().Where(a => officeGroups.Select(g => g.Key).Contains(a.Id))
            .Select(a => new { a.Id, a.Name, a.GovernorateId }).ToDictionaryAsync(a => a.Id, ct);
        var byOffice = officeGroups.Select(g =>
        {
            var rows = g.ToList();
            MetricLead L(MetricAssignment a) => leadById[a.LeadId];
            int Count(Func<MetricAssignment, bool> f) => rows.Count(f);
            bool Sole(MetricAssignment a) => a.Status == LeadAssignmentStatus.Completed
                && byLead[a.LeadId].Count(x => x.Status == LeadAssignmentStatus.Completed) == 1;
            names.TryGetValue(g.Key, out var info);
            double? AvgOf(Func<MetricAssignment, DateTime?> at) => Avg(rows.Where(a => at(a) != null).Select(a => Math.Max(0, (at(a)!.Value - L(a).CreatedAt).TotalMinutes)));
            return new AdminLeadMetricsRowDto(
                g.Key.ToString(), info?.GovernorateId, g.Key, info?.Name, rows.Count, Count(a => a.FirstContactedAt != null),
                Count(a => L(a).ResponseTargetBreachedAt != null && a.FirstContactedAt == null),
                Count(a => L(a).UnhandledSince != null && a.FirstContactedAt == null), Count(a => L(a).EscalationRounds > 0),
                Count(a => a.Status == LeadAssignmentStatus.Completed),
                Count(a => Sole(a) && L(a).CustomerOutcome == LeadCustomerOutcome.AgreedWithOffice),
                Count(a => Sole(a) && L(a).ClosedReason == LeadClosedReason.GraceExpired),
                Count(a => L(a).CustomerOutcome == LeadCustomerOutcome.NoLongerNeeded), Count(a => L(a).ClosedReason == LeadClosedReason.Admin),
                Count(a => a.Status == LeadAssignmentStatus.Completed && L(a).CompletionDisputedAt != null), Count(a => L(a).ReopenCount > 0),
                Count(a => L(a).ClosedAt == null), AvgOf(a => a.ViewedAt), AvgOf(a => a.FirstContactedAt));
        }).ToList();

        var gaps = leads.Where(l => l.Status == LeadStatus.NoEligibleOffice).GroupBy(l => l.GovernorateId)
            .OrderByDescending(g => g.Count()).Take(20).Select(g => new AdminLeadDemandGapDto(g.Key, g.Count())).ToList();

        var o = _options.Value;
        return new AdminLeadMetricsDto(days, nowUtc, overall, byKind, byGov, byOffice, gaps, o.ResponseTargetWorkingDays, o.UnhandledAfterWorkingDays);
    }

    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
}
