using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Application.Locations;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Moderation.Entities;
using HudhudNestApi.Domain.Moderation.Enums;
using HudhudNestApi.Domain.Services.Enums;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Administration;

/// <summary>
/// Reads for the regional surfaces. Each query starts from <see cref="RegionalScopeQueries"/>, so counts and searches
/// are already limited to the governorate. Items the reader has an interest in are left out of the queues of reports and
/// cases, and out of their totals: the person reported must not learn about the report from here.
/// </summary>
internal sealed partial class RegionalReader : IRegionalReader
{
    private const int HistoryLength = 20;

    private readonly AppDbContext _db;
    private readonly ConflictOfInterestChecker _conflicts;
    private readonly TimeProvider _clock;
    private readonly RegionalAdministrationOptions _options;

    public RegionalReader(
        AppDbContext db, ConflictOfInterestChecker conflicts, TimeProvider clock, IOptionsSnapshot<RegionalAdministrationOptions> options)
    {
        _db = db;
        _conflicts = conflicts;
        _clock = clock;
        _options = options.Value;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    // ── The caller ───────────────────────────────────────────────────────

    public async Task<ProvincialMeDto> GetMeAsync(Guid userId, MfaEvidence mfa, CancellationToken ct = default)
    {
        var enrolled = await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.TwoFactorEnabled).SingleOrDefaultAsync(ct);
        var assignment = await _db.AdministrativeAssignments.AsNoTracking()
            .Where(a => a.UserId == userId && (a.Status == AdministrativeAssignmentStatus.Pending
                || a.Status == AdministrativeAssignmentStatus.Active || a.Status == AdministrativeAssignmentStatus.Suspended))
            .SingleOrDefaultAsync(ct);
        var place = assignment is null ? null : await _db.Governorates.AsNoTracking().SingleOrDefaultAsync(g => g.Id == assignment.GovernorateId, ct);
        var effective = _options.Enabled && assignment is not null && assignment.IsEffective(Now) && enrolled && mfa.Verified;

        return new ProvincialMeDto(assignment?.Id, assignment?.GovernorateId, place?.NameAr, place?.NameEn,
            assignment is null ? null : assignment.IsExpired(Now) ? "Expired" : assignment.Status.ToString(),
            assignment?.ActivatedAt, assignment?.ExpiresAt, enrolled, mfa.Verified, mfa.VerifiedAt,
            effective ? AdminPermissions.ForProvinceAdmin : []);
    }

    public async Task<RegionalDashboardDto> GetDashboardAsync(AdminScope.Governorate scope, CancellationToken ct = default)
    {
        var now = Now;
        var cases = await CasesInScope(scope).Where(c => c.Status == ModerationCaseStatus.Open || c.Status == ModerationCaseStatus.InReview
                || c.Status == ModerationCaseStatus.Referred)
            .GroupBy(_ => 1).Select(g => new
            {
                Open = g.Count(c => c.Status != ModerationCaseStatus.Referred),
                Overdue = g.Count(c => c.Status != ModerationCaseStatus.Referred && c.DueAt < now),
                Critical = g.Count(c => c.Status != ModerationCaseStatus.Referred && c.RiskTier == ModerationRiskTier.Critical),
                Referred = g.Count(c => c.Status == ModerationCaseStatus.Referred),
            }).SingleOrDefaultAsync(ct);
        var reports = OpenOnly(ReportsInScope(scope));
        var agencies = _db.Agencies.AsNoTracking().InScope(scope);
        var restricted = _db.AdministrativeRestrictions.AsNoTracking().Where(r => r.LiftedAt == null);

        return new RegionalDashboardDto(
            scope.GovernorateId, cases?.Open ?? 0, cases?.Overdue ?? 0, cases?.Critical ?? 0,
            await reports.CountAsync(ct),
            await reports.CountAsync(r => r.Priority >= ListingReportPriority.High, ct),
            await agencies.CountAsync(a => a.ApprovalStatus == AgencyApprovalStatus.Pending, ct),
            await agencies.CountAsync(a => restricted.Any(r => r.AgencyId == a.Id), ct),
            await _db.ServiceProviderApplications.AsNoTracking().InScope(scope)
                .CountAsync(a => a.Status == ServiceProviderApplicationStatus.Pending, ct),
            await _db.Properties.AsNoTracking().InScope(scope).CountAsync(p => p.TakenDownAt != null, ct)
                + await _db.ShortStayListings.AsNoTracking().InScope(scope).CountAsync(l => l.TakenDownAt != null, ct),
            cases?.Referred ?? 0);
    }

    // ── Reports and cases ────────────────────────────────────────────────

    /// <summary>Reports about listings of the scope; the listing's own governorate decides, not the office's.</summary>
    private IQueryable<ListingReport> ReportsInScope(AdminScope scope)
    {
        var reports = _db.ListingReports.AsNoTracking();
        if (scope is not AdminScope.Governorate) return reports;
        var properties = Impartial(scope).Properties;
        var stays = Impartial(scope).Stays;
        return reports.Where(r => r.ReporterUserId != scope.ActorId && r.ListingOwnerId != scope.ActorId
            && (properties.Any(p => p.Id == r.PropertyId) || stays.Any(l => l.Id == r.ShortStayListingId)));
    }

    private IQueryable<ModerationCase> CasesInScope(AdminScope scope)
    {
        var cases = _db.ModerationCases.AsNoTracking();
        if (scope is not AdminScope.Governorate) return cases;
        var (properties, stays) = Impartial(scope);
        var own = OwnAgencies(scope.ActorId);
        var agencies = _db.Agencies.InScope(scope).Where(a => !own.Contains(a.Id));
        var providers = _db.ServiceProviders.InScope(scope).Where(p => p.UserId != scope.ActorId
            && (p.AgencyId == null || !own.Contains(p.AgencyId.Value)));
        return cases.Where(c => properties.Any(p => p.Id == c.PropertyId) || stays.Any(l => l.Id == c.ShortStayListingId)
            || agencies.Any(a => a.Id == c.AgencyId) || providers.Any(p => p.Id == c.ServiceProviderId));
    }

    /// <summary>The scope's listings without the reader's own and their office's. The engine checks every other relation.</summary>
    private (IQueryable<Domain.Listings.Entities.Property> Properties, IQueryable<Domain.ShortStay.Entities.ShortStayListing> Stays) Impartial(AdminScope scope)
    {
        var own = OwnAgencies(scope.ActorId);
        return (
            _db.Properties.InScope(scope).Where(p => p.OwnerId != scope.ActorId && p.AgentId != scope.ActorId
                && (p.AgencyId == null || !own.Contains(p.AgencyId.Value))),
            _db.ShortStayListings.InScope(scope).Where(l => l.OwnerId != scope.ActorId
                && (l.AgencyId == null || !own.Contains(l.AgencyId.Value))));
    }

    private IQueryable<Guid> OwnAgencies(Guid actorId) => _db.Agencies
        .Where(a => a.OwnerUserId == actorId || _db.UserAccounts.Any(u => u.Id == actorId && u.AgencyId == a.Id)).Select(a => a.Id);

    private static IQueryable<ListingReport> OpenOnly(IQueryable<ListingReport> reports) =>
        reports.Where(r => r.Status != ListingReportStatus.Resolved && r.Status != ListingReportStatus.Dismissed);

    public Task<RegionalPage<RegionalReportDto>> ListReportsAsync(
        AdminScope scope, ReportFilter filter, RegionalPaging paging, CancellationToken ct = default)
    {
        var reports = ReportsInScope(scope);
        if (filter.OpenOnly) reports = OpenOnly(reports);
        if (filter.Status is { } status) reports = reports.Where(r => r.Status == status);
        if (filter.Priority is { } priority) reports = reports.Where(r => r.Priority == priority);
        return PageAsync(ReportRows(reports.OrderByDescending(r => r.Priority).ThenBy(r => r.CreatedAt).ThenBy(r => r.Id)), paging, ct);
    }

    private static IQueryable<RegionalReportDto> ReportRows(IQueryable<ListingReport> reports) => reports.Select(r => new RegionalReportDto(
        r.Id, r.ReferenceNumber, r.PropertyId != null ? AdministrativeResourceType.Property : AdministrativeResourceType.ShortStay,
        r.PropertyId ?? r.ShortStayListingId!.Value, r.ListingTitleSnapshot, r.Reason, r.Status, r.Priority, r.CreatedAt,
        EF.Property<uint>(r, "xmin")));

    public async Task<RegionalReportDetailDto?> GetReportAsync(AdminScope scope, Guid id, CancellationToken ct = default)
    {
        var report = await ReportsInScope(scope).SingleOrDefaultAsync(r => r.Id == id, ct);
        if (report is null) return null;
        var target = report.PropertyId is { } propertyId
            ? new AdministrativeTarget(AdministrativeResourceType.Property, propertyId)
            : new AdministrativeTarget(AdministrativeResourceType.ShortStay, report.ShortStayListingId!.Value);
        if (scope is AdminScope.Governorate && await HasInterestAsync(scope.ActorId, target, report.ReporterUserId, ct)) return null;

        var dto = await ReportRows(_db.ListingReports.AsNoTracking().Where(r => r.Id == id)).SingleAsync(ct);
        var byReporter = _db.ListingReports.AsNoTracking().Where(r => r.ReporterUserId == report.ReporterUserId);
        var actions = report.Status switch
        {
            ListingReportStatus.New => new[] { "startReview", "close" },
            ListingReportStatus.UnderReview or ListingReportStatus.WaitingForInformation or ListingReportStatus.ActionRequired
                => ["requestInfo", "markActionRequired", "close"],
            _ => ["reopen"],
        };
        // Counts about the reporter, never who they are.
        return new RegionalReportDetailDto(dto, report.Details, report.InfoRequest, report.Outcome, report.ResolutionNote,
            await byReporter.CountAsync(ct), await byReporter.CountAsync(r => r.Status == ListingReportStatus.Dismissed, ct),
            await OpenOnly(_db.ListingReports.AsNoTracking())
                .CountAsync(r => r.PropertyId == report.PropertyId && r.ShortStayListingId == report.ShortStayListingId, ct),
            actions);
    }

    public Task<RegionalPage<RegionalCaseDto>> ListCasesAsync(
        AdminScope scope, CaseFilter filter, RegionalPaging paging, CancellationToken ct = default)
    {
        var cases = CasesInScope(scope);
        cases = filter.Status is { } status
            ? cases.Where(c => c.Status == status)
            : cases.Where(c => c.Status == ModerationCaseStatus.Open || c.Status == ModerationCaseStatus.InReview);
        if (filter.Tier is { } tier) cases = cases.Where(c => c.RiskTier == tier);
        return PageAsync(CaseRows(cases.OrderByDescending(c => c.RiskTier).ThenBy(c => c.DueAt).ThenBy(c => c.Id), scope.ActorId), paging, ct);
    }

    public async Task<RegionalCaseDto?> GetCaseAsync(AdminScope scope, Guid id, CancellationToken ct = default)
    {
        var item = await CasesInScope(scope).SingleOrDefaultAsync(c => c.Id == id, ct);
        if (item is null || (scope is AdminScope.Governorate && await HasInterestAsync(scope.ActorId, item.Target, null, ct))) return null;
        return await CaseRows(_db.ModerationCases.AsNoTracking().Where(c => c.Id == id), scope.ActorId).SingleAsync(ct);
    }

    /// <summary>The version is the resource's, because that is what a decision about the case is checked against. Null once the resource is deleted.</summary>
    private IQueryable<RegionalCaseDto> CaseRows(IQueryable<ModerationCase> cases, Guid actorId)
    {
        var now = Now;
        return from c in cases
               let property = _db.Properties.Where(p => p.Id == c.PropertyId)
                   .Select(p => new { p.Title, p.GovernorateId, Version = EF.Property<uint>(p, "xmin") }).FirstOrDefault()
               let stay = _db.ShortStayListings.Where(l => l.Id == c.ShortStayListingId)
                   .Select(l => new { l.Title, l.GovernorateId, Version = EF.Property<uint>(l, "xmin") }).FirstOrDefault()
               let agency = _db.Agencies.Where(a => a.Id == c.AgencyId)
                   .Select(a => new { a.Name, a.GovernorateId, Version = EF.Property<uint>(a, "xmin") }).FirstOrDefault()
               let provider = _db.ServiceProviders.Where(p => p.Id == c.ServiceProviderId)
                   .Select(p => new { p.DisplayName, p.HeadquartersGovernorateId, Version = EF.Property<uint>(p, "xmin") }).FirstOrDefault()
               select new RegionalCaseDto(c.Id,
                   c.PropertyId != null ? AdministrativeResourceType.Property : c.ShortStayListingId != null ? AdministrativeResourceType.ShortStay
                       : c.AgencyId != null ? AdministrativeResourceType.Agency : AdministrativeResourceType.ServiceProvider,
                   (c.PropertyId ?? c.ShortStayListingId ?? c.AgencyId ?? c.ServiceProviderId)!.Value,
                   (property != null ? property.Title : stay != null ? stay.Title : agency != null ? agency.Name : provider != null ? provider.DisplayName : "-"),
                   (property != null ? property.GovernorateId : stay != null ? stay.GovernorateId : agency != null ? agency.GovernorateId
                       : provider != null ? provider.HeadquartersGovernorateId : null),
                   c.Trigger, c.Status, c.CentralReason, c.RiskTier, c.RiskScore, c.RiskSignals, c.DueAt,
                   c.DueAt < now && (c.Status == ModerationCaseStatus.Open || c.Status == ModerationCaseStatus.InReview),
                   c.AssignedToUserId == actorId, c.CreatedAt,
                   (property != null ? property.Version : stay != null ? stay.Version : agency != null ? agency.Version
                       : provider != null ? provider.Version : (uint?)null));
    }

    /// <summary>What someone with an interest may still do: pass the item on.</summary>
    private static readonly string[] ReferOnly = ["refer"];

    private async Task<bool> IsInterestedAsync(AdminScope scope, AdministrativeTarget target, CancellationToken ct) =>
        scope is AdminScope.Governorate && await HasInterestAsync(scope.ActorId, target, null, ct);

    /// <summary>Passed on to central administration and not settled there yet: nothing is left for the governorate to decide.</summary>
    private async Task<bool> IsReferredAsync(AdminScope scope, AdministrativeTarget target, CancellationToken ct)
    {
        if (scope is not AdminScope.Governorate) return false;
        var (property, stay, agency, provider) = (target.PropertyId, target.ShortStayListingId, target.AgencyId, target.ServiceProviderId);
        return await _db.ModerationCases.AsNoTracking().AnyAsync(c => c.Status == ModerationCaseStatus.Referred && c.PropertyId == property
            && c.ShortStayListingId == stay && c.AgencyId == agency && c.ServiceProviderId == provider, ct);
    }

    private async Task<bool> HasInterestAsync(Guid actorId, AdministrativeTarget target, Guid? reporterId, CancellationToken ct)
    {
        InterestedParties? parties = target.Type switch
        {
            AdministrativeResourceType.Property => await _db.Properties.AsNoTracking().Where(p => p.Id == target.Id)
                .Select(p => new InterestedParties(target.Type, p.Id, p.OwnerId, p.AgentId, p.AgencyId, null, null, null, null, p.Id, null)).SingleOrDefaultAsync(ct),
            AdministrativeResourceType.ShortStay => await _db.ShortStayListings.AsNoTracking().Where(l => l.Id == target.Id)
                .Select(l => new InterestedParties(target.Type, l.Id, l.OwnerId, null, l.AgencyId, null, null, null, null, null, null)).SingleOrDefaultAsync(ct),
            AdministrativeResourceType.Agency => await _db.Agencies.AsNoTracking().Where(a => a.Id == target.Id)
                .Select(a => new InterestedParties(target.Type, a.Id, a.OwnerUserId, null, a.Id, null, null, null, null, null, null)).SingleOrDefaultAsync(ct),
            _ => await _db.ServiceProviders.AsNoTracking().Where(p => p.Id == target.Id)
                .Select(p => new InterestedParties(target.Type, p.Id, null, null, null, p.UserId, p.AgencyId, null, null, null, p.Id)).SingleOrDefaultAsync(ct),
        };
        return parties is null || (await _conflicts.FindAsync(actorId, parties with { ReporterId = reporterId }, ct)).Count > 0;
    }

    // ── Shared ───────────────────────────────────────────────────────────

    private static async Task<RegionalPage<T>> PageAsync<T>(IQueryable<T> rows, RegionalPaging paging, CancellationToken ct) => new(
        await rows.Skip(paging.Skip).Take(paging.PageSize).ToListAsync(ct), paging.Page, paging.PageSize, await rows.CountAsync(ct));

    private static string? Like(string? search) => string.IsNullOrWhiteSpace(search)
        ? null : $"%{LocationTextNormalizer.EscapeLike(search.Trim()[..Math.Min(search.Trim().Length, 100)])}%";

    private async Task<string> OwnerNameAsync(Guid userId, CancellationToken ct) =>
        (await _db.UserAccounts.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, ct))?.GetPublicName() ?? "-";

    private async Task<IReadOnlyList<RestrictionDto>> RestrictionsAsync(AdministrativeTarget target, CancellationToken ct)
    {
        var (property, stay, agency, provider) = (target.PropertyId, target.ShortStayListingId, target.AgencyId, target.ServiceProviderId);
        return await _db.AdministrativeRestrictions.AsNoTracking()
            .Where(r => r.LiftedAt == null && r.PropertyId == property && r.ShortStayListingId == stay && r.AgencyId == agency && r.ServiceProviderId == provider)
            .OrderBy(r => r.ImposedAt).Select(r => new RestrictionDto(r.Authority, r.Kind, r.ReasonCode, r.ImposedAt)).ToListAsync(ct);
    }

    /// <summary>A listing taken down before restriction rows existed is shown the way the engine will treat it.</summary>
    private async Task<IReadOnlyList<RestrictionDto>> ListingRestrictionsAsync(ListingHandle listing, CancellationToken ct)
    {
        if (listing.TakenDownAt() is not { } since) return [];
        var rows = await RestrictionsAsync(listing.Target, ct);
        if (rows.Count > 0) return rows;
        var (authority, code) = AdministrativeRestrictionService.LegacySource(listing.TakenDownReason());
        return [new(authority, RestrictionKind.Hidden, code, since)];
    }

    private async Task<IReadOnlyList<DecisionDto>> HistoryAsync(AdminScope scope, AdministrativeResourceType type, Guid id, CancellationToken ct) =>
        await MapDecisionsAsync(scope, _db.AdministrativeDecisions.AsNoTracking().Where(d => d.ResourceType == type && d.ResourceId == id)
            .OrderByDescending(d => d.Number).Take(HistoryLength), ct);

    public async Task<RegionalPage<DecisionDto>> ListDecisionsAsync(
        AdminScope scope, DecisionFilter filter, RegionalPaging paging, CancellationToken ct = default)
    {
        var rows = _db.AdministrativeDecisions.AsNoTracking();
        rows = scope switch
        {
            AdminScope.Central => filter.GovernorateId is { } g ? rows.Where(d => d.ResourceGovernorateId == g || d.ScopeGovernorateId == g) : rows,
            // Decisions about assignments and referrals are about the administrators themselves, former ones included.
            AdminScope.Governorate own => rows.Where(d => (d.ResourceGovernorateId == own.GovernorateId || d.ScopeGovernorateId == own.GovernorateId)
                && d.ResourceType != AdministrativeResourceType.Assignment && d.ResourceType != AdministrativeResourceType.Referral
                && d.ResourceType != AdministrativeResourceType.AccessRequest),
            _ => rows.Where(_ => false),
        };
        if (scope is AdminScope.Governorate) rows = WithoutOwnInterests(rows, scope.ActorId);
        if (scope is AdminScope.Central && filter.ActorUserId is { } actor) rows = rows.Where(d => d.ActorUserId == actor);
        if (!string.IsNullOrWhiteSpace(filter.Action)) rows = rows.Where(d => d.Action == filter.Action);
        if (filter.FromUtc is { } from) rows = rows.Where(d => d.OccurredAt >= from);
        if (filter.ToUtc is { } to) rows = rows.Where(d => d.OccurredAt < to);
        return new(await MapDecisionsAsync(scope, rows.OrderByDescending(d => d.Number).Skip(paging.Skip).Take(paging.PageSize), ct),
            paging.Page, paging.PageSize, await rows.CountAsync(ct));
    }

    /// <summary>
    /// The log leaves out what earlier administrators decided about the reader's own listings, office or provider profile,
    /// and about reports and cases concerning them. What the reader decided themselves stays.
    /// </summary>
    private IQueryable<AdministrativeDecision> WithoutOwnInterests(IQueryable<AdministrativeDecision> decisions, Guid actorId)
    {
        var own = OwnAgencies(actorId);
        var properties = _db.Properties.IgnoreQueryFilters().Where(p => p.OwnerId == actorId || p.AgentId == actorId
            || (p.AgencyId != null && own.Contains(p.AgencyId.Value))).Select(p => p.Id);
        var stays = _db.ShortStayListings.IgnoreQueryFilters().Where(l => l.OwnerId == actorId
            || (l.AgencyId != null && own.Contains(l.AgencyId.Value))).Select(l => l.Id);
        var providers = _db.ServiceProviders.IgnoreQueryFilters().Where(p => p.UserId == actorId
            || (p.AgencyId != null && own.Contains(p.AgencyId.Value))).Select(p => p.Id);
        return decisions.Where(d => d.ActorUserId == actorId || !(
            properties.Contains(d.ResourceId) || stays.Contains(d.ResourceId) || own.Contains(d.ResourceId) || providers.Contains(d.ResourceId)
            || _db.ServiceProviderApplications.Any(a => a.Id == d.ResourceId && a.ApplicantUserId == actorId)
            || _db.ServiceReviews.IgnoreQueryFilters().Any(r => r.Id == d.ResourceId && (r.ReviewerId == actorId || providers.Contains(r.ServiceProviderId)))
            || _db.ListingReports.Any(r => r.Id == d.ResourceId && (r.ReporterUserId == actorId || r.ListingOwnerId == actorId
                || (r.PropertyId != null && properties.Contains(r.PropertyId.Value)) || (r.ShortStayListingId != null && stays.Contains(r.ShortStayListingId.Value))))
            || _db.ModerationCases.Any(c => c.Id == d.ResourceId && (
                (c.PropertyId != null && properties.Contains(c.PropertyId.Value)) || (c.ShortStayListingId != null && stays.Contains(c.ShortStayListingId.Value))
                || (c.AgencyId != null && own.Contains(c.AgencyId.Value)) || (c.ServiceProviderId != null && providers.Contains(c.ServiceProviderId.Value))))));
    }

    /// <summary>
    /// A province reads that central administration or another province decided, and the reason code. The free text, the
    /// person and the recorded state stay with the authority that took the decision.
    /// </summary>
    private async Task<IReadOnlyList<DecisionDto>> MapDecisionsAsync(AdminScope scope, IQueryable<AdministrativeDecision> decisions, CancellationToken ct)
    {
        var rows = await decisions.Select(d => new
        {
            Decision = d,
            Reason = _db.AdministrativeDecisionReasons.Where(r => r.DecisionId == d.Id).Select(r => r.ReasonText).FirstOrDefault(),
            Reversed = _db.AdministrativeDecisions.Any(o => o.OverridesDecisionId == d.Id),
        }).ToListAsync(ct);
        return [.. rows.Select(row =>
        {
            var d = row.Decision;
            var full = scope is AdminScope.Central || (scope is AdminScope.Governorate g && d.ScopeGovernorateId == g.GovernorateId);
            return new DecisionDto(d.Id, d.ReferenceNumber, d.OccurredAt, d.ActorRole, scope is AdminScope.Central ? d.ActorUserId : null,
                full || d.ScopeGovernorateId is null ? d.ScopeGovernorateId : null, d.Action, d.ResourceType, d.ResourceId, d.ResourceGovernorateId,
                full ? d.PreviousState : "{}", full ? d.NewState : "{}", d.ReasonCode, full ? row.Reason : null, d.OverridesDecisionId, row.Reversed);
        })];
    }
}
