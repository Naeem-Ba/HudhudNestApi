using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Notifications.Localization;
using HudhudNestApi.Application.Services.ProviderOnboarding;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Domain.Services.Entities;
using HudhudNestApi.Domain.Services.Enums;

namespace HudhudNestApi.Infrastructure.Administration;

// Offices, service providers, their applications and reviews.
internal sealed partial class AdministrativeDecisionEngine
{
    private static InterestedParties PartiesOf(Agency a) =>
        new(AdministrativeResourceType.Agency, a.Id, OwnerId: a.OwnerUserId, AgencyId: a.Id);

    private static InterestedParties PartiesOf(ServiceProvider p) =>
        new(AdministrativeResourceType.ServiceProvider, p.Id, ProviderUserId: p.UserId, ProviderAgencyId: p.AgencyId, ServiceProviderId: p.Id);

    // ── Offices ──────────────────────────────────────────────────────────

    private async Task<PlannedDecision> PlanAgencyAsync(ResourceCommand command, AdminScope scope, CancellationToken ct)
    {
        if (command.ResourceType != AdministrativeResourceType.Agency) throw NotFound();
        var agency = await _db.Agencies.InScope(scope).SingleOrDefaultAsync(a => a.Id == command.ResourceId, ct) ?? throw NotFound();
        var target = new AdministrativeTarget(AdministrativeResourceType.Agency, agency.Id);
        var active = await _restrictions.GetActiveAsync(target, ct);

        var (action, key) = command.Action switch
        {
            AdministrativeAction.ApproveOffice => ("offices.approve", NotificationKeys.AgencyApproved),
            AdministrativeAction.RejectOffice => ("offices.reject", NotificationKeys.AgencyRejected),
            AdministrativeAction.SuspendOffice => ("offices.suspend", NotificationKeys.AgencySuspended),
            _ => ("offices.reactivate", NotificationKeys.AgencyReactivated),
        };

        var listingsChanged = 0;
        async Task Apply(Guid decisionId)
        {
            switch (command.Action)
            {
                case AdministrativeAction.ApproveOffice:
                case AdministrativeAction.RejectOffice:
                    // An office central administration sent back to Pending is still decided by its governorate.
                    agency.DecideApproval(command.Action == AdministrativeAction.ApproveOffice, Now);
                    if (command.Action == AdministrativeAction.RejectOffice)
                        await _cases.OpenForOfficeListingsAsync(agency.Id, "OFFICE_REJECTED", ct);
                    break;

                case AdministrativeAction.SuspendOffice:
                    if (active.Any(r => r.Authority == Authority(scope)))
                        throw new ConflictException("The office is already suspended.", AdministrationErrorCodes.AlreadyRestricted);
                    _db.AdministrativeRestrictions.Add(AdministrativeRestriction.Impose(
                        target, RestrictionKind.Suspended, Authority(scope), command.ReasonCode, decisionId, null, Now));
                    listingsChanged = await _restrictions.HideOfficeListingsAsync(agency.Id, decisionId, ct);
                    break;

                default:
                    LiftHuman(active, scope, decisionId); // The owner's own IsActive switch is not touched.
                    listingsChanged = await _restrictions.ReleaseOfficeListingsAsync(agency.Id, decisionId, ct);
                    break;
            }
        }

        return new PlannedDecision(action, AdministrativeResourceType.Agency, agency.Id, agency.GovernorateId, PartiesOf(agency), agency,
            () => new
            {
                approval = agency.ApprovalStatus.ToString(),
                active = agency.IsActive,
                listingsChanged,
                restrictions = _db.AdministrativeRestrictions.Local.Where(r => r.IsActive && r.AgencyId == agency.Id)
                    .Select(r => r.Authority.ToString()).Order().ToArray(),
            }, Apply)
        {
            Notify = () => _notifications.NotifyFoundingOfficeAsync(agency.OwnerUserId, NotificationType.AgencyAdministrationDecision,
                NotificationText.Of(key, ("name", NotificationText.FromLiteral(agency.Name)),
                    ("reason", NotificationText.FromLiteral(command.Reason ?? string.Empty))),
                agency.Id, $"agd:{agency.Id:N}:{action}:{Now:yyyyMMddHHmmss}", ct),
        };
    }

    /// <summary>Central lifts every human restriction; a governorate lifts only its own and only when nothing central holds.</summary>
    private void LiftHuman(IReadOnlyList<AdministrativeRestriction> active, AdminScope scope, Guid decisionId)
    {
        if (active.Count == 0)
            throw new ConflictException("There is no suspension to end.", AdministrationErrorCodes.NotRestricted);
        if (scope is AdminScope.Governorate && active.Any(r => r.Authority != RestrictionAuthority.Provincial))
            throw CentralDecision();
        foreach (var restriction in active)
            restriction.Lift(decisionId, Now);
    }

    // ── Service providers ────────────────────────────────────────────────

    private async Task<PlannedDecision> PlanProviderAsync(ResourceCommand command, AdminScope scope, CancellationToken ct)
    {
        if (command.ResourceType != AdministrativeResourceType.ServiceProvider) throw NotFound();
        var provider = await _db.ServiceProviders.InScope(scope).SingleOrDefaultAsync(p => p.Id == command.ResourceId, ct) ?? throw NotFound();
        var target = new AdministrativeTarget(AdministrativeResourceType.ServiceProvider, provider.Id);
        var active = await ProviderRestrictionsAsync(provider, ct);
        var reason = command.Reason?.Trim() ?? string.Empty;

        var (action, eventType, key) = command.Action switch
        {
            AdministrativeAction.SuspendProvider => ("providers.suspend", ServiceProviderEventType.ProviderSuspended, NotificationKeys.ProviderSuspended),
            AdministrativeAction.ReactivateProvider => ("providers.reactivate", ServiceProviderEventType.ProviderReactivated, NotificationKeys.ProviderReactivated),
            _ => ("providers.revoke", ServiceProviderEventType.ProviderRevoked, NotificationKeys.ProviderRevoked),
        };

        Task Apply(Guid decisionId)
        {
            switch (command.Action)
            {
                case AdministrativeAction.SuspendProvider:
                    if (active.Any(r => r.Authority == Authority(scope)))
                        throw new ConflictException("يمكن إيقاف المزوّد النشط فقط.", AdministrationErrorCodes.AlreadyRestricted);
                    if (active.Count == 0) provider.Suspend(reason, Now); // Otherwise already suspended by the other authority.
                    _db.AdministrativeRestrictions.Add(AdministrativeRestriction.Impose(
                        target, RestrictionKind.Suspended, Authority(scope), command.ReasonCode, decisionId, null, Now));
                    break;
                case AdministrativeAction.ReactivateProvider:
                    if (scope is AdminScope.Governorate && active.Any(r => r.Authority != RestrictionAuthority.Provincial))
                        throw CentralDecision();
                    provider.Reactivate(Now); // Refuses anything that is not suspended.
                    foreach (var restriction in active) restriction.Lift(decisionId, Now);
                    break;
                default:
                    RequireCentral(scope);
                    provider.Revoke(reason, Now);
                    foreach (var restriction in active) restriction.Lift(decisionId, Now);
                    break;
            }
            provider.UpdatedByUserId = scope.ActorId;
            _db.ServiceProviderEvents.Add(ServiceProviderEvent.Record(
                null, provider.Id, scope.ActorId, eventType, reason.Length == 0 ? null : reason, isInternal: false, Now));
            return Task.CompletedTask;
        }

        return new PlannedDecision(action, target.Type, provider.Id, provider.HeadquartersGovernorateId, PartiesOf(provider), provider,
            ProviderState(provider), Apply)
        {
            Notify = () => _notifications.NotifyServiceProviderUpdateAsync(provider.UserId, NotificationType.ServiceProviderStatusChanged,
                NotificationText.Of(key, ("name", NotificationText.FromLiteral(provider.DisplayName)), ("reason", NotificationText.FromLiteral(reason))),
                provider.Id, ct),
        };
    }

    private Func<object> ProviderState(ServiceProvider provider) => () => new
    {
        status = provider.Status.ToString(),
        restrictions = _db.AdministrativeRestrictions.Local.Where(r => r.IsActive && r.ServiceProviderId == provider.Id)
            .Select(r => r.Authority.ToString()).Order().ToArray(),
    };

    /// <summary>A provider suspended before this table existed was suspended centrally; the row is added on first contact.</summary>
    private async Task<IReadOnlyList<AdministrativeRestriction>> ProviderRestrictionsAsync(ServiceProvider provider, CancellationToken ct)
    {
        var target = new AdministrativeTarget(AdministrativeResourceType.ServiceProvider, provider.Id);
        var active = await _restrictions.GetActiveAsync(target, ct);
        if (provider.Status != ServiceProviderStatus.Suspended) // Brought back by a version that wrote no rows.
        {
            await _restrictions.CloseOutdatedAsync(target, active, ct);
            return [];
        }
        if (active.Count > 0) return active;
        var adopted = AdministrativeRestriction.Impose(target, RestrictionKind.Suspended, RestrictionAuthority.Central,
            DecisionReasonCodes.LegacyTakeDown, null, null, provider.UpdatedAt, isLegacy: true);
        _db.AdministrativeRestrictions.Add(adopted);
        return [adopted];
    }

    // ── Applications ─────────────────────────────────────────────────────

    private async Task<PlannedDecision> PlanApplicationAsync(ApplicationCommand command, AdminScope scope, CancellationToken ct)
    {
        var application = await _db.ServiceProviderApplications.InScope(scope)
            .SingleOrDefaultAsync(a => a.Id == command.ApplicationId, ct) ?? throw NotFound();
        var reason = command.Reason?.Trim() ?? string.Empty;
        var (action, type, text) = command.Decision switch
        {
            ApplicationDecision.Approve => ("providers.approve", NotificationType.ServiceProviderApplicationApproved,
                NotificationText.Of(NotificationKeys.ProviderApplicationApproved, ("ref", application.ReferenceNumber))),
            ApplicationDecision.Reject => ("providers.reject", NotificationType.ServiceProviderApplicationRejected,
                NotificationText.Of(NotificationKeys.ProviderApplicationRejected, ("ref", application.ReferenceNumber), ("reason", NotificationText.FromLiteral(reason)))),
            _ => ("providers.request_info", NotificationType.ServiceProviderApplicationInfoRequested,
                NotificationText.Of(NotificationKeys.ProviderApplicationInfoRequested, ("ref", application.ReferenceNumber), ("message", NotificationText.FromLiteral(reason)))),
        };

        async Task Apply(Guid decisionId)
        {
            application.UpdatedByUserId = scope.ActorId;
            switch (command.Decision)
            {
                case ApplicationDecision.Approve:
                    await ApproveAsync(decisionId);
                    return;
                case ApplicationDecision.Reject:
                    application.Reject(reason, scope.ActorId, Now);
                    break;
                default:
                    application.RequestInfo(reason, scope.ActorId, Now);
                    break;
            }
            _db.ServiceProviderEvents.Add(ServiceProviderEvent.Record(application.Id, null, scope.ActorId,
                command.Decision == ApplicationDecision.Reject ? ServiceProviderEventType.ApplicationRejected : ServiceProviderEventType.InfoRequested,
                reason, isInternal: false, Now));
        }

        async Task ApproveAsync(Guid decisionId)
        {
            // Approving brings an existing profile back to life. A governorate must not undo a central suspension or
            // revocation that way, nor take over a provider whose headquarters is elsewhere.
            var existing = await _db.ServiceProviders.SingleOrDefaultAsync(p => p.UserId == application.ApplicantUserId, ct);
            var held = existing is null ? [] : await ProviderRestrictionsAsync(existing, ct);
            if (scope is AdminScope.Governorate province && existing is not null
                && (existing.Status == ServiceProviderStatus.Revoked || held.Any(r => r.Authority != RestrictionAuthority.Provincial)
                    || (existing.HeadquartersGovernorateId is { } seat && seat != province.GovernorateId)))
                throw CentralDecision();

            _db.Jurisdiction = new JurisdictionContext(JurisdictionChangeActor.Central, scope.ActorId, "PROVIDER_APPROVAL", decisionId);
            await _providerApproval.ApplyAsync(application, new ServiceProviderGrant(
                scope.ActorId, command.Categories, command.ServiceAreaGovernorateIds, DisplayName: null, VerificationLevel: null, command.Reason), Now, ct);
            foreach (var restriction in held) restriction.Lift(decisionId, Now);
        }

        return new PlannedDecision(action, AdministrativeResourceType.ProviderApplication, application.Id, application.HeadquartersGovernorateId,
            new(AdministrativeResourceType.ProviderApplication, application.Id, ProviderUserId: application.ApplicantUserId),
            application, () => new { status = application.Status.ToString(), providerId = application.ServiceProviderId }, Apply)
        {
            Notify = () => _notifications.NotifyServiceProviderUpdateAsync(application.ApplicantUserId, type, text, application.Id, ct),
        };
    }

    // ── Reviews of a service ─────────────────────────────────────────────

    private async Task<PlannedDecision> PlanReviewAsync(ReviewVisibilityCommand command, AdminScope scope, CancellationToken ct)
    {
        var review = await _db.ServiceReviews.SingleOrDefaultAsync(r => r.Id == command.ReviewId, ct) ?? throw NotFound();
        var provider = await _db.ServiceProviders.InScope(scope).SingleOrDefaultAsync(p => p.Id == review.ServiceProviderId, ct) ?? throw NotFound();
        return new PlannedDecision(command.Hidden ? "reviews.hide" : "reviews.show", AdministrativeResourceType.ServiceReview, review.Id,
            provider.HeadquartersGovernorateId,
            PartiesOf(provider) with { Type = AdministrativeResourceType.ServiceReview, ResourceId = review.Id, RequesterId = review.ReviewerId },
            provider, () => new { hidden = review.IsHidden }, async _ =>
            {
                if (review.IsHidden == command.Hidden)
                    throw new ConflictException("The review already has this visibility.", AdministrationErrorCodes.ResourceState);
                if (!command.Hidden && scope is AdminScope.Governorate && !await HiddenLocallyAsync(review.Id, ct))
                    throw CentralDecision();
                if (command.Hidden) review.Hide(command.Reason!, Now); else review.Unhide(Now);
            });
    }

    /// <summary>A review hidden without a decision row was hidden centrally before this feature.</summary>
    private async Task<bool> HiddenLocallyAsync(Guid reviewId, CancellationToken ct) =>
        await _db.AdministrativeDecisions.AsNoTracking()
            .Where(d => d.ResourceType == AdministrativeResourceType.ServiceReview && d.ResourceId == reviewId && d.Action == "reviews.hide")
            .OrderByDescending(d => d.Number).Select(d => d.ScopeGovernorateId).FirstOrDefaultAsync(ct) is not null;
}
