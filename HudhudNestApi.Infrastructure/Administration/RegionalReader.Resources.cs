using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Services.Entities;
using HudhudNestApi.Domain.Services.Enums;
using HudhudNestApi.Domain.ShortStay.Entities;

namespace HudhudNestApi.Infrastructure.Administration;

// Listings, offices, providers, and the lists only central administration has.
internal sealed partial class RegionalReader
{
    // ── Listings ─────────────────────────────────────────────────────────

    public Task<RegionalPage<RegionalListingDto>> ListListingsAsync(
        AdminScope scope, ListingFilter filter, RegionalPaging paging, CancellationToken ct = default)
    {
        var like = Like(filter.Search);
        if (filter.Kind == AdministrativeResourceType.ShortStay)
        {
            var stays = _db.ShortStayListings.AsNoTracking().InScope(scope);
            if (filter.Published is { } live) stays = stays.Where(l => l.IsPublished == live);
            if (filter.Restricted is { } held) stays = stays.Where(l => (l.TakenDownAt != null) == held);
            if (like is not null) stays = stays.Where(l => EF.Functions.ILike(l.Title, like) || EF.Functions.ILike(l.City!, like));
            return PageAsync(StayRows(stays.OrderByDescending(l => l.CreatedAt).ThenBy(l => l.Id)), paging, ct);
        }

        var properties = _db.Properties.AsNoTracking().InScope(scope);
        if (filter.Published is { } published) properties = properties.Where(p => p.IsPublished == published);
        if (filter.Restricted is { } restricted) properties = properties.Where(p => (p.TakenDownAt != null) == restricted);
        if (like is not null) properties = properties.Where(p => EF.Functions.ILike(p.Title, like) || EF.Functions.ILike(p.City!, like));
        return PageAsync(PropertyRows(properties.OrderByDescending(p => p.CreatedAt).ThenBy(p => p.Id)), paging, ct);
    }

    private IQueryable<RegionalListingDto> PropertyRows(IQueryable<Property> query) => query.Select(p => new RegionalListingDto(
        AdministrativeResourceType.Property, p.Id, p.Title, p.GovernorateId, p.City, p.IsPublished, p.TakenDownAt != null, p.AgencyId,
        _db.Agencies.Where(a => a.Id == p.AgencyId).Select(a => a.Name).FirstOrDefault(), p.CreatedAt, EF.Property<uint>(p, "xmin")));

    private IQueryable<RegionalListingDto> StayRows(IQueryable<ShortStayListing> query) => query.Select(l => new RegionalListingDto(
        AdministrativeResourceType.ShortStay, l.Id, l.Title, l.GovernorateId, l.City, l.IsPublished, l.TakenDownAt != null, l.AgencyId,
        _db.Agencies.Where(a => a.Id == l.AgencyId).Select(a => a.Name).FirstOrDefault(), l.CreatedAt, EF.Property<uint>(l, "xmin")));

    public async Task<RegionalListingDetailDto?> GetListingAsync(
        AdminScope scope, AdministrativeResourceType kind, Guid id, CancellationToken ct = default)
    {
        RegionalListingDto row;
        ListingHandle handle;
        string? description;
        List<string> images;
        if (kind == AdministrativeResourceType.Property)
        {
            var property = await _db.Properties.AsNoTracking().InScope(scope).SingleOrDefaultAsync(p => p.Id == id, ct);
            if (property is null) return null;
            row = await PropertyRows(_db.Properties.AsNoTracking().InScope(scope).Where(p => p.Id == id)).SingleAsync(ct);
            (handle, description) = (ListingHandle.For(property), property.Description);
            images = await _db.Set<PropertyImage>().AsNoTracking().Where(i => i.PropertyId == id)
                .OrderByDescending(i => i.IsMain).ThenBy(i => i.SortOrder).Select(i => i.Url).ToListAsync(ct);
        }
        else if (kind == AdministrativeResourceType.ShortStay)
        {
            var stay = await _db.ShortStayListings.AsNoTracking().InScope(scope).Include(l => l.Photos).SingleOrDefaultAsync(l => l.Id == id, ct);
            if (stay is null) return null;
            row = await StayRows(_db.ShortStayListings.AsNoTracking().InScope(scope).Where(l => l.Id == id)).SingleAsync(ct);
            (handle, description, images) = (ListingHandle.For(stay), stay.Description, [.. stay.Photos.Select(p => p.Url)]);
        }
        else
        {
            return null;
        }

        var restrictions = await ListingRestrictionsAsync(handle, ct);
        var target = handle.Target;
        var interested = await IsInterestedAsync(scope, target, ct);
        var contact = await _db.Users.AsNoTracking().Where(u => u.Id == handle.OwnerId)
            .Select(u => u.PhoneNumberConfirmed || u.EmailConfirmed).SingleOrDefaultAsync(ct);
        return new RegionalListingDetailDto(row, description, images, await OwnerNameAsync(handle.OwnerId, ct), contact, restrictions,
            interested ? [] : await HistoryAsync(scope, kind, id, ct),
            interested ? null : await OpenOnly(_db.ListingReports.AsNoTracking())
                .CountAsync(r => r.PropertyId == target.PropertyId && r.ShortStayListingId == target.ShortStayListingId, ct),
            interested || await IsReferredAsync(scope, target, ct) ? ReferOnly : ListingActions(scope, restrictions));
    }

    private static IReadOnlyList<string> ListingActions(AdminScope scope, IReadOnlyList<RestrictionDto> active)
    {
        var mine = scope is AdminScope.Central ? RestrictionAuthority.Central : RestrictionAuthority.Provincial;
        var actions = new List<string>();
        if (active.All(r => r.Authority != mine)) actions.Add("hide");
        if (scope is AdminScope.Central ? active.Count > 0
            : active.Any(r => r.Authority == RestrictionAuthority.Provincial) && active.All(r => r.Authority != RestrictionAuthority.Central))
            actions.Add("restore");
        if (scope is AdminScope.Governorate) actions.Add("refer");
        return actions;
    }

    /// <summary>Suspension of an office or a provider: the same rule for both.</summary>
    private static IEnumerable<string> SuspensionActions(AdminScope scope, IReadOnlyList<RestrictionDto> active)
    {
        var mine = scope is AdminScope.Central ? RestrictionAuthority.Central : RestrictionAuthority.Provincial;
        if (active.All(r => r.Authority != mine)) yield return "suspend";
        if (active.Count > 0 && (scope is AdminScope.Central || active.All(r => r.Authority == RestrictionAuthority.Provincial))) yield return "reactivate";
    }

    // ── Offices ──────────────────────────────────────────────────────────

    public Task<RegionalPage<RegionalAgencyDto>> ListAgenciesAsync(
        AdminScope scope, AgencyFilter filter, RegionalPaging paging, CancellationToken ct = default)
    {
        var agencies = _db.Agencies.AsNoTracking().InScope(scope);
        if (filter.Approval is { } approval) agencies = agencies.Where(a => a.ApprovalStatus == approval);
        if (filter.Suspended is { } suspended)
            agencies = agencies.Where(a => _db.AdministrativeRestrictions.Any(r => r.AgencyId == a.Id && r.LiftedAt == null) == suspended);
        if (Like(filter.Search) is { } like) agencies = agencies.Where(a => EF.Functions.ILike(a.Name, like) || EF.Functions.ILike(a.Slug, like));
        return PageAsync(AgencyRows(agencies.OrderByDescending(a => a.CreatedAt).ThenBy(a => a.Id)), paging, ct);
    }

    private IQueryable<RegionalAgencyDto> AgencyRows(IQueryable<Agency> query) => query.Select(a => new RegionalAgencyDto(
        a.Id, a.Name, a.Slug, a.GovernorateId, a.City, a.IsActive, a.ApprovalStatus, a.ApprovalDecidedAt,
        _db.AdministrativeRestrictions.Any(r => r.AgencyId == a.Id && r.LiftedAt == null), a.CreatedAt, EF.Property<uint>(a, "xmin")));

    public async Task<RegionalAgencyDetailDto?> GetAgencyAsync(AdminScope scope, Guid id, CancellationToken ct = default)
    {
        var agency = await _db.Agencies.AsNoTracking().InScope(scope).SingleOrDefaultAsync(a => a.Id == id, ct);
        if (agency is null) return null;
        var row = await AgencyRows(_db.Agencies.AsNoTracking().InScope(scope).Where(a => a.Id == id)).SingleAsync(ct);
        var restrictions = await RestrictionsAsync(new(AdministrativeResourceType.Agency, id), ct);
        var actions = new List<string>();
        var interested = await IsInterestedAsync(scope, new(AdministrativeResourceType.Agency, id), ct);
        if (!interested && !await IsReferredAsync(scope, new(AdministrativeResourceType.Agency, id), ct))
        {
            if (agency.ApprovalStatus == AgencyApprovalStatus.Pending) actions.AddRange(["approve", "reject"]);
            actions.AddRange(SuspensionActions(scope, restrictions));
        }
        if (scope is AdminScope.Governorate) actions.Add("refer");
        return new RegionalAgencyDetailDto(row, agency.Description, agency.LicenseNumber, await OwnerNameAsync(agency.OwnerUserId, ct),
            await _db.UserAccounts.AsNoTracking().CountAsync(u => u.AgencyId == id, ct), restrictions,
            interested ? [] : await HistoryAsync(scope, AdministrativeResourceType.Agency, id, ct), actions);
    }

    // ── Providers ────────────────────────────────────────────────────────

    public Task<RegionalPage<RegionalProviderDto>> ListProvidersAsync(
        AdminScope scope, ProviderFilter filter, RegionalPaging paging, CancellationToken ct = default)
    {
        var providers = _db.ServiceProviders.AsNoTracking().InScope(scope);
        if (filter.Status is { } status) providers = providers.Where(p => p.Status == status);
        if (Like(filter.Search) is { } like) providers = providers.Where(p => EF.Functions.ILike(p.DisplayName, like));
        return PageAsync(ProviderRows(providers.OrderByDescending(p => p.CreatedAt).ThenBy(p => p.Id)), paging, ct);
    }

    private static IQueryable<RegionalProviderDto> ProviderRows(IQueryable<ServiceProvider> query) => query.Select(p => new RegionalProviderDto(
        p.Id, p.DisplayName, p.HeadquartersGovernorateId, p.CoverageGovernorateIds, p.Status, p.ApprovedCategories, p.CreatedAt,
        EF.Property<uint>(p, "xmin")));

    public async Task<RegionalProviderDetailDto?> GetProviderAsync(AdminScope scope, Guid id, CancellationToken ct = default)
    {
        var row = await ProviderRows(_db.ServiceProviders.AsNoTracking().InScope(scope).Where(p => p.Id == id)).SingleOrDefaultAsync(ct);
        if (row is null) return null;
        var restrictions = row.Status == ServiceProviderStatus.Suspended ? await RestrictionsAsync(new(AdministrativeResourceType.ServiceProvider, id), ct) : [];
        if (restrictions.Count == 0 && row.Status == ServiceProviderStatus.Suspended) // Suspended before rows existed: central.
            restrictions = [new(RestrictionAuthority.Central, RestrictionKind.Suspended, DecisionReasonCodes.LegacyTakeDown, row.CreatedAt)];

        var actions = new List<string>();
        var interested = await IsInterestedAsync(scope, new(AdministrativeResourceType.ServiceProvider, id), ct);
        if (!interested && !await IsReferredAsync(scope, new(AdministrativeResourceType.ServiceProvider, id), ct))
        {
            if (row.Status != ServiceProviderStatus.Revoked) actions.AddRange(SuspensionActions(scope, restrictions));
            actions.Add("moderateReviews");
        }
        if (scope is AdminScope.Governorate) actions.Add("refer");
        var reviews = await _db.ServiceReviews.AsNoTracking().Where(r => r.ServiceProviderId == id)
            .OrderByDescending(r => r.CreatedAt).Take(HistoryLength)
            .Select(r => new RegionalReviewDto(r.Id, r.Rating, r.Comment, r.IsHidden, r.CreatedAt)).ToListAsync(ct);
        return new RegionalProviderDetailDto(row, reviews, restrictions,
            interested ? [] : await HistoryAsync(scope, AdministrativeResourceType.ServiceProvider, id, ct), actions);
    }

    public async Task<RegionalPage<RegionalApplicationDto>> ListApplicationsAsync(
        AdminScope scope, ServiceProviderApplicationStatus? status, RegionalPaging paging, CancellationToken ct = default)
    {
        var applications = _db.ServiceProviderApplications.AsNoTracking().InScope(scope);
        applications = status is { } wanted ? applications.Where(a => a.Status == wanted)
            : applications.Where(a => a.Status == ServiceProviderApplicationStatus.Pending);
        return new(await ApplicationsAsync(applications.OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).Skip(paging.Skip).Take(paging.PageSize), ct),
            paging.Page, paging.PageSize, await applications.CountAsync(ct));
    }

    public async Task<RegionalApplicationDto?> GetApplicationAsync(AdminScope scope, Guid id, CancellationToken ct = default)
    {
        var query = _db.ServiceProviderApplications.AsNoTracking().InScope(scope).Where(a => a.Id == id);
        var row = (await ApplicationsAsync(query, ct)).SingleOrDefault();
        if (row is null || scope is not AdminScope.Governorate) return row;
        var applicant = await query.Select(a => a.ApplicantUserId).SingleAsync(ct);
        var interested = (await _conflicts.FindAsync(scope.ActorId, new(AdministrativeResourceType.ProviderApplication, id, ProviderUserId: applicant), ct)).Count > 0;
        return row with { AllowedActions = interested ? ReferOnly : [.. row.AllowedActions, "refer"] };
    }

    private static async Task<IReadOnlyList<RegionalApplicationDto>> ApplicationsAsync(IQueryable<ServiceProviderApplication> query, CancellationToken ct)
    {
        var rows = await query.Select(a => new { Application = a, Version = EF.Property<uint>(a, "xmin") }).ToListAsync(ct);
        return [.. rows.Select(row =>
        {
            var a = row.Application;
            return new RegionalApplicationDto(a.Id, a.ReferenceNumber, a.DisplayName, a.HeadquartersGovernorateId, a.RequestedGovernorateIds,
                a.RequestedCategories, a.Status, a.Experience, a.CompanyName, a.LicenseNumber, a.CreatedAt, row.Version,
                a.Status == ServiceProviderApplicationStatus.Pending ? ["approve", "reject", "requestInfo"] : []);
        })];
    }

    // ── Central administration ───────────────────────────────────────────

    public async Task<IReadOnlyList<GovernorateOverviewDto>> GetOverviewAsync(AdminScope.Central scope, CancellationToken ct = default)
    {
        var governorates = await _db.Governorates.AsNoTracking().Where(g => g.IsActive).OrderBy(g => g.SortOrder).ToListAsync(ct);
        var active = await AdministrativeAssignmentService.Rows(_db, _db.AdministrativeAssignments.AsNoTracking()
            .Where(a => a.Status == AdministrativeAssignmentStatus.Active)).ToListAsync(ct);
        var agencies = await _db.Agencies.AsNoTracking().Where(a => a.ApprovalStatus == AgencyApprovalStatus.Pending && a.GovernorateId != null)
            .GroupBy(a => a.GovernorateId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var decisions = await _db.AdministrativeDecisions.AsNoTracking().Where(d => d.ScopeGovernorateId != null)
            .GroupBy(d => d.ScopeGovernorateId!.Value).Select(g => new { g.Key, Last = g.Max(d => d.OccurredAt) }).ToDictionaryAsync(g => g.Key, g => g.Last, ct);
        var now = Now;
        var openCases = await _db.ModerationCases.AsNoTracking()
            .Where(c => c.Status == ModerationCaseStatus.Open || c.Status == ModerationCaseStatus.InReview)
            .Select(c => new
            {
                GovernorateId = _db.Properties.Where(p => p.Id == c.PropertyId).Select(p => p.GovernorateId).FirstOrDefault()
                    ?? _db.ShortStayListings.Where(l => l.Id == c.ShortStayListingId).Select(l => l.GovernorateId).FirstOrDefault()
                    ?? _db.Agencies.Where(a => a.Id == c.AgencyId).Select(a => a.GovernorateId).FirstOrDefault()
                    ?? _db.ServiceProviders.Where(p => p.Id == c.ServiceProviderId).Select(p => p.HeadquartersGovernorateId).FirstOrDefault(),
                c.DueAt,
            })
            .GroupBy(c => c.GovernorateId).Select(g => new { g.Key, Open = g.Count(), Overdue = g.Count(c => c.DueAt < now) }).ToListAsync(ct);
        var reports = await OpenOnly(_db.ListingReports.AsNoTracking())
            .Select(r => _db.Properties.Where(p => p.Id == r.PropertyId).Select(p => p.GovernorateId).FirstOrDefault()
                ?? _db.ShortStayListings.Where(l => l.Id == r.ShortStayListingId).Select(l => l.GovernorateId).FirstOrDefault())
            .GroupBy(g => g).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);

        return [.. governorates.Select(g => new GovernorateOverviewDto(g.Id, g.NameAr, g.NameEn,
            active.Where(r => r.Assignment.GovernorateId == g.Id).Select(r => AdministrativeAssignmentService.ToDto(r, now)).SingleOrDefault(),
            openCases.Find(c => c.Key == g.Id)?.Open ?? 0, openCases.Find(c => c.Key == g.Id)?.Overdue ?? 0,
            reports.Find(r => r.Key == g.Id)?.Count ?? 0, agencies.GetValueOrDefault(g.Id),
            decisions.TryGetValue(g.Id, out var last) ? last : null))];
    }

    public async Task<RegionalPage<AssignmentDto>> ListAssignmentsAsync(
        AdminScope.Central scope, int? governorateId, AdministrativeAssignmentStatus? status, RegionalPaging paging, CancellationToken ct = default)
    {
        var assignments = _db.AdministrativeAssignments.AsNoTracking();
        if (governorateId is { } g) assignments = assignments.Where(a => a.GovernorateId == g);
        if (status is { } s) assignments = assignments.Where(a => a.Status == s);
        var rows = await AdministrativeAssignmentService.Rows(_db,
            assignments.OrderByDescending(a => a.CreatedAt).ThenBy(a => a.Id).Skip(paging.Skip).Take(paging.PageSize)).ToListAsync(ct);
        var now = Now;
        return new([.. rows.Select(r => AdministrativeAssignmentService.ToDto(r, now))], paging.Page, paging.PageSize, await assignments.CountAsync(ct));
    }

    /// <summary>What no governorate handles: referred, overdue, without a governorate, or in one nobody is active for.</summary>
    public Task<RegionalPage<RegionalCaseDto>> ListCentralQueueAsync(AdminScope.Central scope, RegionalPaging paging, CancellationToken ct = default)
    {
        var now = Now;
        var served = _db.AdministrativeAssignments.AsNoTracking()
            .Where(a => a.Status == AdministrativeAssignmentStatus.Active && (a.ExpiresAt == null || a.ExpiresAt > now)).Select(a => a.GovernorateId);
        var open = _db.ModerationCases.AsNoTracking().Where(c => c.Status == ModerationCaseStatus.Referred
            || ((c.Status == ModerationCaseStatus.Open || c.Status == ModerationCaseStatus.InReview) && (c.DueAt < now
                || !(_db.Properties.Any(p => p.Id == c.PropertyId && p.GovernorateId != null && served.Contains(p.GovernorateId.Value))
                    || _db.ShortStayListings.Any(l => l.Id == c.ShortStayListingId && l.GovernorateId != null && served.Contains(l.GovernorateId.Value))
                    || _db.Agencies.Any(a => a.Id == c.AgencyId && a.GovernorateId != null && served.Contains(a.GovernorateId.Value))
                    || _db.ServiceProviders.Any(p => p.Id == c.ServiceProviderId && p.HeadquartersGovernorateId != null
                        && served.Contains(p.HeadquartersGovernorateId.Value))))));
        return PageAsync(CaseRows(open.OrderByDescending(c => c.RiskTier).ThenBy(c => c.DueAt).ThenBy(c => c.Id), scope.ActorId), paging, ct);
    }

    public Task<RegionalPage<UnassignedDto>> ListUnassignedAsync(
        AdminScope.Central scope, AdministrativeResourceType type, RegionalPaging paging, CancellationToken ct = default)
    {
        var rows = type switch
        {
            AdministrativeResourceType.Property => _db.Properties.AsNoTracking().Where(p => p.GovernorateId == null)
                .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).Select(p => new UnassignedDto(type, p.Id, p.Title, p.City, p.CreatedAt, EF.Property<uint>(p, "xmin"))),
            AdministrativeResourceType.ShortStay => _db.ShortStayListings.AsNoTracking().Where(l => l.GovernorateId == null)
                .OrderBy(l => l.CreatedAt).ThenBy(l => l.Id).Select(l => new UnassignedDto(type, l.Id, l.Title, l.City, l.CreatedAt, EF.Property<uint>(l, "xmin"))),
            AdministrativeResourceType.Agency => _db.Agencies.AsNoTracking().Where(a => a.GovernorateId == null)
                .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).Select(a => new UnassignedDto(type, a.Id, a.Name, a.City, a.CreatedAt, EF.Property<uint>(a, "xmin"))),
            AdministrativeResourceType.ServiceProvider => _db.ServiceProviders.AsNoTracking().Where(p => p.HeadquartersGovernorateId == null)
                .OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).Select(p => new UnassignedDto(type, p.Id, p.DisplayName, null, p.CreatedAt, EF.Property<uint>(p, "xmin"))),
            _ => _db.ServiceProviderApplications.AsNoTracking()
                .Where(a => a.HeadquartersGovernorateId == null && a.Status == ServiceProviderApplicationStatus.Pending)
                .OrderBy(a => a.CreatedAt).ThenBy(a => a.Id)
                .Select(a => new UnassignedDto(AdministrativeResourceType.ProviderApplication, a.Id, a.DisplayName, null, a.CreatedAt, EF.Property<uint>(a, "xmin"))),
        };
        return PageAsync(rows, paging, ct);
    }

    public async Task<RegionalPage<ReferralDto>> ListReferralsAsync(
        AdminScope.Central scope, ConflictReferralStatus? status, RegionalPaging paging, CancellationToken ct = default)
    {
        var referrals = _db.ConflictOfInterestReferrals.AsNoTracking();
        if (status is { } s) referrals = referrals.Where(r => r.Status == s);
        var rows = await referrals.OrderByDescending(r => r.CreatedAt).ThenBy(r => r.Id).Skip(paging.Skip).Take(paging.PageSize)
            .Select(r => new
            {
                Referral = r,
                Account = _db.UserAccounts.IgnoreQueryFilters().FirstOrDefault(u => u.Id == r.UserId),
                GovernorateId = _db.AdministrativeAssignments.Where(a => a.Id == r.AssignmentId).Select(a => (int?)a.GovernorateId).FirstOrDefault(),
                Version = EF.Property<uint>(r, "xmin"),
            }).ToListAsync(ct);
        return new([.. rows.Select(x => new ReferralDto(x.Referral.Id, x.Referral.ResourceType, x.Referral.ResourceId, x.Referral.UserId,
            x.Account?.GetPublicName() ?? "-", x.GovernorateId, x.Referral.RelationCodes, x.Referral.Origin, x.Referral.Status,
            x.Referral.AttemptedAction, x.Referral.CreatedAt, x.Referral.ResolvedAt, x.Version))],
            paging.Page, paging.PageSize, await referrals.CountAsync(ct));
    }
}
