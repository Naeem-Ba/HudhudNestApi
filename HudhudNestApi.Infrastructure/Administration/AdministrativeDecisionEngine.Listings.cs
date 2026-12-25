using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Moderation;
using HudhudNestApi.Application.Notifications.Localization;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Moderation.Enums;
using HudhudNestApi.Domain.Moderation.Entities;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Infrastructure.Administration;

// Listings: hide and restore, review cases, reports.
internal sealed partial class AdministrativeDecisionEngine
{
    /// <summary>One listing of either kind, already inside the scope.</summary>
    private sealed record LoadedListing(
        ListingHandle Handle, object Entity, string Title, int? GovernorateId, InterestedParties Parties);

    private async Task<LoadedListing?> FindListingAsync(AdministrativeTarget target, AdminScope scope, CancellationToken ct)
    {
        if (target.Type == AdministrativeResourceType.Property)
        {
            var p = await _db.Properties.InScope(scope).SingleOrDefaultAsync(x => x.Id == target.Id, ct);
            return p is null ? null : new(ListingHandle.For(p), p, p.Title, p.GovernorateId,
                new(target.Type, p.Id, OwnerId: p.OwnerId, AgentId: p.AgentId, AgencyId: p.AgencyId, PropertyId: p.Id));
        }
        if (target.Type == AdministrativeResourceType.ShortStay)
        {
            var l = await _db.ShortStayListings.InScope(scope).SingleOrDefaultAsync(x => x.Id == target.Id, ct);
            return l is null ? null : new(ListingHandle.For(l), l, l.Title, l.GovernorateId,
                new(target.Type, l.Id, OwnerId: l.OwnerId, AgencyId: l.AgencyId));
        }
        return null;
    }

    private Func<object> ListingState(LoadedListing listing)
    {
        // Restrictions are loaded before the plan runs, so this reads memory only.
        var target = listing.Handle.Target;
        return () => new
        {
            published = listing.Handle.IsPublished(),
            takenDown = listing.Handle.TakenDownAt() is not null,
            restrictions = _db.AdministrativeRestrictions.Local
                .Where(r => r.IsActive && r.PropertyId == target.PropertyId && r.ShortStayListingId == target.ShortStayListingId
                    && r.AgencyId == null && r.ServiceProviderId == null)
                .Select(r => r.Authority.ToString()).Order().ToArray(),
        };
    }

    private async Task<PlannedDecision> PlanListingAsync(ResourceCommand command, AdminScope scope, CancellationToken ct)
    {
        var listing = await FindListingAsync(new(command.ResourceType, command.ResourceId), scope, ct) ?? throw NotFound();
        var target = listing.Handle.Target;
        var active = await _restrictions.GetActiveForListingAsync(listing.Handle, ct);
        var hide = command.Action == AdministrativeAction.HideListing;
        var linkedCase = command.CaseId is { } caseId ? await FindCaseOfAsync(caseId, target, scope, ct) : null;
        var report = command.ReportId is { } reportId
            ? await _db.ListingReports.SingleOrDefaultAsync(r => r.Id == reportId && r.PropertyId == target.PropertyId
                && r.ShortStayListingId == target.ShortStayListingId, ct) ?? throw NotFound()
            : null;
        var parties = listing.Parties with { ReporterId = report?.ReporterUserId };
        var ownerText = command.Reason?.Trim() is { Length: > 0 } text ? text : command.ReasonCode;

        async Task Apply(Guid decisionId)
        {
            if (hide)
            {
                if (active.Any(r => r.Authority == Authority(scope)))
                    throw new ConflictException("The listing is already taken down.", AdministrationErrorCodes.AlreadyRestricted);
                await _restrictions.ImposeOnListingAsync(listing.Handle, Authority(scope), command.ReasonCode, ownerText, scope.ActorId, decisionId, ct);
                linkedCase?.Decide(decisionId, Now);
            }
            else
            {
                await RestoreAsync(decisionId);
            }

            if (report is not null)
            {
                report.MarkReviewed(Now);
                report.UpdatedAt = Now;
                _db.ListingReportEvents.Add(ListingReportEvent.Record(report.Id, scope.ActorId,
                    hide ? ListingReportEventType.ListingTakenDown : ListingReportEventType.ListingRestored,
                    isInternal: true, Now, note: command.Reason));
            }
        }

        async Task RestoreAsync(Guid decisionId)
        {
            if (active.Count == 0)
                throw new ConflictException("The listing is not taken down.", AdministrationErrorCodes.NotRestricted);
            if (scope is AdminScope.Governorate)
            {
                if (active.Any(r => r.Authority == RestrictionAuthority.Central)) throw CentralDecision();
                if (active.All(r => r.Authority == RestrictionAuthority.System))
                    throw new ConflictException("The listing is hidden by an automatic rule, not by a decision.", AdministrationErrorCodes.NotRestricted);
                await _restrictions.LiftFromListingAsync(listing.Handle, r => r.Authority == RestrictionAuthority.Provincial, scope.ActorId, decisionId, ct);
                return;
            }
            // Central lifts every human decision. A rule of the system (plan ended, account disabled) stays unless it is
            // the only thing left, which is how an administrator has always been able to bring such a listing back.
            var onlySystem = active.All(r => r.Authority == RestrictionAuthority.System);
            // A listing does not leave a suspended office's suspension on its own.
            if (onlySystem && active.Any(r => r.ReasonCode == DecisionReasonCodes.AgencySuspended) && listing.Parties.AgencyId is { } office)
                await _standing.EnsureNotSuspendedAsync(office, ct);
            await _restrictions.LiftFromListingAsync(listing.Handle,
                r => onlySystem || r.Authority != RestrictionAuthority.System, scope.ActorId, decisionId, ct);
        }

        return new PlannedDecision(hide ? "listings.hide" : "listings.restore", target.Type, target.Id, listing.GovernorateId,
            parties, listing.Entity, ListingState(listing), Apply)
        {
            CaseId = linkedCase?.Id,
            Notify = () => hide || listing.Handle.TakenDownAt() is null
                ? NotifyListingAsync(listing, hide ? NotificationType.ListingTakenDown : NotificationType.ListingRestored,
                    hide ? NotificationText.FromLiteral(ownerText) : NotificationText.Empty, ct)
                : Task.CompletedTask, // Still held back by someone else: "restored" would be untrue.
        };
    }

    private Task NotifyListingAsync(LoadedListing listing, NotificationType type, NotificationText detail, CancellationToken ct) =>
        listing.Handle.Target.Type == AdministrativeResourceType.Property
            ? _notifications.NotifyPropertyUpdateAsync(listing.Handle.OwnerId, listing.Handle.Target.Id, listing.Title, type, detail, relatedEntityId: null, ct)
            : _notifications.NotifyShortStayBookingUpdateAsync(listing.Handle.OwnerId, listing.Handle.Target.Id, listing.Title, type,
                type == NotificationType.ListingRestored
                    ? NotificationText.Of(NotificationKeys.ShortStayListingRestoredDetail, ("title", listing.Title)) : detail, ct);

    // ── Review cases ─────────────────────────────────────────────────────

    /// <summary>The case's resource decides who may see the case, so the scope is checked on the resource.</summary>
    private async Task<(ModerationCase Case, PlannedParts Resource)> LoadCaseAsync(Guid caseId, AdminScope scope, CancellationToken ct)
    {
        var item = await _db.ModerationCases.SingleOrDefaultAsync(c => c.Id == caseId, ct) ?? throw NotFound();
        return (item, await LoadPartsAsync(item.Target, scope, ct) ?? throw NotFound());
    }

    private async Task<ModerationCase> FindCaseOfAsync(Guid caseId, AdministrativeTarget target, AdminScope scope, CancellationToken ct)
    {
        var item = await _db.ModerationCases.SingleOrDefaultAsync(c => c.Id == caseId, ct);
        if (item is null || item.Target != target) throw NotFound();
        EnsureCaseIsOurs(item, scope);
        return item;
    }

    private static void EnsureCaseIsOurs(ModerationCase item, AdminScope scope)
    {
        if (scope is AdminScope.Governorate && item.Status == ModerationCaseStatus.Referred)
            throw new ConflictException("The case was referred to central administration.", AdministrationErrorCodes.ReferredToCentral);
    }

    private async Task EnsureNotReferredAsync(AdministrativeTarget target, CancellationToken ct)
    {
        if (await OpenCaseAsync(target, ct) is { Status: ModerationCaseStatus.Referred })
            throw new ConflictException("The case was referred to central administration.", AdministrationErrorCodes.ReferredToCentral);
    }

    private Task<ModerationCase?> OpenCaseAsync(AdministrativeTarget target, CancellationToken ct) => _cases.FindOpenAsync(target, ct);

    private static Func<object> CaseState(ModerationCase item) => () => new { status = item.Status.ToString(), tier = item.RiskTier.ToString() };

    private async Task<PlannedDecision> PlanCaseStartAsync(StartCaseCommand command, AdminScope scope, CancellationToken ct)
    {
        var (item, resource) = await LoadCaseAsync(command.CaseId, scope, ct);
        // The version is the RESOURCE's: it is what the reviewer read. The case itself is guarded by its status.
        return new PlannedDecision("listings.review_start", AdministrativeResourceType.ModerationCase, item.Id, resource.GovernorateId,
            resource.Parties, resource.Entity, CaseState(item), _ =>
            {
                EnsureCaseIsOurs(item, scope);
                item.Start(scope.ActorId);
                return Task.CompletedTask;
            })
        { CaseId = item.Id };
    }

    private async Task<PlannedDecision> PlanCaseDecisionAsync(DecideCaseCommand command, AdminScope scope, CancellationToken ct)
    {
        var (item, resource) = await LoadCaseAsync(command.CaseId, scope, ct);
        var correction = command.Outcome == CaseOutcome.RequestCorrection;
        return new PlannedDecision(correction ? "listings.request_correction" : "listings.no_violation",
            AdministrativeResourceType.ModerationCase, item.Id, resource.GovernorateId, resource.Parties, resource.Entity, CaseState(item), id =>
            {
                EnsureCaseIsOurs(item, scope);
                if (scope is AdminScope.Governorate && item.Status != ModerationCaseStatus.InReview)
                    throw new ConflictException("Start the review before deciding.", "CASE_STATE");
                item.Decide(id, Now);
                return Task.CompletedTask;
            })
        {
            CaseId = item.Id,
            Notify = () => correction && resource.Listing is { } listing
                ? NotifyListingAsync(listing, NotificationType.PropertyStatusChanged, NotificationText.FromLiteral(command.Reason ?? string.Empty), ct)
                : Task.CompletedTask,
        };
    }

    // ── Reports ──────────────────────────────────────────────────────────

    private async Task<PlannedDecision> PlanReportAsync(ReportCommand command, AdminScope scope, CancellationToken ct)
    {
        var report = await _db.ListingReports.SingleOrDefaultAsync(r => r.Id == command.ReportId, ct) ?? throw NotFound();
        var listing = await FindListingAsync(ListingTarget(report.PropertyId, report.ShortStayListingId), scope, ct);
        if (listing is null && scope is AdminScope.Governorate) throw NotFound(); // A deleted listing's report is central.

        var transition = command.Decision switch
        {
            ReportDecision.StartReview => ListingReportTransition.StartReview,
            ReportDecision.RequestInfo => ListingReportTransition.RequestInfo,
            ReportDecision.MarkActionRequired => ListingReportTransition.MarkActionRequired,
            ReportDecision.Close => ListingReportTransition.Close,
            _ => ListingReportTransition.Reopen,
        };
        if (scope is AdminScope.Governorate && transition == ListingReportTransition.Reopen
            && !await ClosedLocallyAsync(report.Id, ct))
            throw CentralDecision();

        ListingReportEvent? entry = null;
        var parties = (listing?.Parties ?? new InterestedParties(AdministrativeResourceType.ListingReport, report.Id, OwnerId: report.ListingOwnerId))
            with
        { ReporterId = report.ReporterUserId };

        return new PlannedDecision(ListingReportTransitions.ActionName(transition), AdministrativeResourceType.ListingReport, report.Id,
            listing?.GovernorateId, parties, report,
            () => new { status = report.Status.ToString(), outcome = report.Outcome?.ToString(), listingId = report.ListingId },
            async _ =>
            {
                if (listing is not null && scope is AdminScope.Governorate) await EnsureNotReferredAsync(listing.Handle.Target, ct);
                entry = await _reportTransitions.ApplyAsync(report, new(transition, command.Reason, command.Outcome), scope.ActorId, Now, ct);
                _db.ListingReportEvents.Add(entry);
            })
        {
            Notify = () => transition switch
            {
                ListingReportTransition.RequestInfo => _reportNotifier.NotifyReporterInfoRequestedAsync(report, entry!.Id, command.Reason!, ct),
                ListingReportTransition.Close => _reportNotifier.NotifyReporterClosedAsync(report, ct),
                _ => Task.CompletedTask,
            },
        };
    }

    /// <summary>A close without a decision row predates this feature and was central.</summary>
    private async Task<bool> ClosedLocallyAsync(Guid reportId, CancellationToken ct) =>
        await _db.AdministrativeDecisions.AsNoTracking()
            .Where(d => d.ResourceType == AdministrativeResourceType.ListingReport && d.ResourceId == reportId && d.Action == "reports.close")
            .OrderByDescending(d => d.Number).Select(d => d.ActorRole).FirstOrDefaultAsync(ct) == RoleNames.ProvinceAdmin;
}
