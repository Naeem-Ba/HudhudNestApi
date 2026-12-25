using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Services.Entities;
using HudhudNestApi.Domain.ShortStay.Entities;

namespace HudhudNestApi.Infrastructure.Administration;

// Referrals (from a governorate) and what only central administration does: resolve, relocate, reverse.
internal sealed partial class AdministrativeDecisionEngine
{
    private sealed record PlannedParts(object Entity, int? GovernorateId, InterestedParties Parties, LoadedListing? Listing = null);

    private async Task<PlannedParts?> LoadPartsAsync(AdministrativeTarget target, AdminScope scope, CancellationToken ct)
    {
        switch (target.Type)
        {
            case AdministrativeResourceType.Property or AdministrativeResourceType.ShortStay:
                var listing = await FindListingAsync(target, scope, ct);
                return listing is null ? null : new(listing.Entity, listing.GovernorateId, listing.Parties, listing);
            case AdministrativeResourceType.Agency:
                var agency = await _db.Agencies.InScope(scope).SingleOrDefaultAsync(a => a.Id == target.Id, ct);
                return agency is null ? null : new(agency, agency.GovernorateId, PartiesOf(agency));
            case AdministrativeResourceType.ServiceProvider:
                var provider = await _db.ServiceProviders.InScope(scope).SingleOrDefaultAsync(p => p.Id == target.Id, ct);
                return provider is null ? null : new(provider, provider.HeadquartersGovernorateId, PartiesOf(provider));
            case AdministrativeResourceType.ProviderApplication:
                var application = await _db.ServiceProviderApplications.InScope(scope).SingleOrDefaultAsync(a => a.Id == target.Id, ct);
                return application is null ? null : new(application, application.HeadquartersGovernorateId,
                    new(target.Type, application.Id, ProviderUserId: application.ApplicantUserId));
            default:
                return null;
        }
    }

    /// <summary>The people behind any resource a central administrator can decide about; null when it is gone.</summary>
    private async Task<InterestedParties?> FindPartiesAsync(AdministrativeResourceType type, Guid id, CancellationToken ct)
    {
        var central = new AdminScope.Central(Guid.Empty);
        switch (type)
        {
            case AdministrativeResourceType.ListingReport:
                var report = await _db.ListingReports.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
                if (report is null) return null;
                var listing = await FindListingAsync(ListingTarget(report.PropertyId, report.ShortStayListingId), central, ct);
                return (listing?.Parties ?? new(type, id, OwnerId: report.ListingOwnerId)) with { ReporterId = report.ReporterUserId };
            case AdministrativeResourceType.ServiceReview:
                var review = await _db.ServiceReviews.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
                var provider = review is null ? null : await _db.ServiceProviders.AsNoTracking().SingleOrDefaultAsync(p => p.Id == review.ServiceProviderId, ct);
                return provider is null ? null : PartiesOf(provider) with { Type = type, ResourceId = id, RequesterId = review!.ReviewerId };
            case AdministrativeResourceType.ModerationCase:
                var item = await _db.ModerationCases.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct);
                return item is null ? null : (await LoadPartsAsync(item.Target, central, ct))?.Parties;
            default:
                return (await LoadPartsAsync(new(type, id), central, ct))?.Parties;
        }
    }

    /// <summary>The conflict rule for the central commands that do not run through the pipeline.</summary>
    public async Task EnsureNoConflictAsync(AdministrativeResourceType type, Guid resourceId, string action, Guid centralActorId, CancellationToken ct)
    {
        // Untracked, so that the handler reads its rows again under its own lock.
        var tracking = _db.ChangeTracker.QueryTrackingBehavior;
        _db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        IReadOnlyList<string> relations;
        try
        {
            relations = await FindPartiesAsync(type, resourceId, ct) is { } parties ? await _conflicts.FindAsync(centralActorId, parties, ct) : [];
        }
        finally
        {
            _db.ChangeTracker.QueryTrackingBehavior = tracking;
        }
        if (relations.Count == 0) return; // Also when the resource is gone: the command answers "not found" itself.
        await RecordConflictAsync(new ConflictOfInterestException(type, resourceId, relations, action), new AdminScope.Central(centralActorId));
        throw Conflicted();
    }

    // ── Referral ─────────────────────────────────────────────────────────

    private async Task<PlannedDecision> PlanReferAsync(ReferCommand command, AdminScope scope, CancellationToken ct)
    {
        if (scope is not AdminScope.Governorate province)
            throw new ForbiddenException("Central administration has nobody to refer to.", AdministrationErrorCodes.PermissionMissing);
        var target = new AdministrativeTarget(command.ResourceType, command.ResourceId);
        var resource = await LoadPartsAsync(target, scope, ct) ?? throw NotFound();
        var declared = command.ReasonCode == DecisionReasonCodes.ConflictDeclared;
        var hasQueue = target.Type != AdministrativeResourceType.ProviderApplication;
        if (!declared && !hasQueue)
            throw new ConflictException("An application is referred only for a conflict of interest.", AdministrationErrorCodes.ResourceState);

        var open = hasQueue ? await OpenCaseAsync(target, ct) : null;
        return new PlannedDecision("cases.refer", target.Type, target.Id, resource.GovernorateId, resource.Parties, resource.Entity,
            () => new { caseStatus = (open?.Status)?.ToString(), declared }, async _ =>
            {
                if (declared && !await _db.ConflictOfInterestReferrals.AnyAsync(r => r.UserId == scope.ActorId
                        && r.ResourceType == target.Type && r.ResourceId == target.Id && r.Status == ConflictReferralStatus.Open, ct))
                    _db.ConflictOfInterestReferrals.Add(ConflictOfInterestReferral.Open(target.Type, target.Id, province.AssignmentId,
                        scope.ActorId, ["SELF_DECLARED"], ConflictReferralOrigin.Declared, null, Now));
                if (!hasQueue) return;

                if (open is { Status: ModerationCaseStatus.Referred })
                {
                    if (declared) return; // Already with central administration; the personal block is what was missing.
                    throw new ConflictException("The case was already referred.", AdministrationErrorCodes.ReferredToCentral);
                }
                open ??= _cases.OpenManually(target, "REFERRAL");
                open.Refer(command.ReasonCode);
            })
        { ChecksConflicts = false };
    }

    private async Task<PlannedDecision> PlanResolveReferralAsync(ResolveReferralCommand command, AdminScope.Central scope, CancellationToken ct)
    {
        var referral = await _db.ConflictOfInterestReferrals.SingleOrDefaultAsync(r => r.Id == command.ReferralId, ct) ?? throw NotFound();
        if (referral.UserId == scope.ActorId)
            throw new ForbiddenException("Nobody resolves their own referral.", AdministrationErrorCodes.ConflictOfInterest);
        // Closing the referral of a resource is a decision about it, so the resource's own relations count.
        var parties = await FindPartiesAsync(referral.ResourceType, referral.ResourceId, ct)
            ?? new(AdministrativeResourceType.Referral, referral.Id);
        var governorate = await _db.AdministrativeAssignments.AsNoTracking().Where(a => a.Id == referral.AssignmentId)
            .Select(a => (int?)a.GovernorateId).SingleOrDefaultAsync(ct);
        return new PlannedDecision("referrals.resolve", AdministrativeResourceType.Referral, referral.Id, governorate,
            parties, referral, () => new { status = referral.Status.ToString() }, id =>
            {
                referral.Resolve(id, Now); // Closes the item for central; the person stays blocked from the resource.
                return Task.CompletedTask;
            });
    }

    // ── Jurisdiction ─────────────────────────────────────────────────────

    private async Task<PlannedDecision> PlanJurisdictionAsync(JurisdictionCommand command, AdminScope.Central scope, CancellationToken ct)
    {
        var target = new AdministrativeTarget(command.ResourceType, command.ResourceId);
        var resource = await LoadPartsAsync(target, scope, ct) ?? throw NotFound();
        if (!await _db.Governorates.AsNoTracking().AnyAsync(g => g.Id == command.GovernorateId && g.IsActive, ct))
            throw new ConflictException("The governorate does not exist.", AdministrationErrorCodes.UnknownGovernorate);
        if (command.OnlyIfUnset && resource.GovernorateId is not null)
            throw new ConflictException("The item already has a governorate.", AdministrationErrorCodes.AlreadyClassified);
        if (!command.OnlyIfUnset && resource.GovernorateId is null)
            throw new ConflictException("The item has no governorate yet.", AdministrationErrorCodes.NotClassified);
        if (resource.GovernorateId == command.GovernorateId)
            throw new ConflictException("The item is already in this governorate.", AdministrationErrorCodes.ResourceState);

        int? Current() => (int?)GovernorateProperty(resource.Entity).CurrentValue;
        return new PlannedDecision(command.OnlyIfUnset ? "jurisdiction.classify" : "jurisdiction.relocate", target.Type, target.Id,
            command.GovernorateId, resource.Parties, resource.Entity,
            () => new
            {
                governorateId = Current(),
                evidence = command.Evidence.ToString(),
                districtId = SubLocation(resource.Entity, "DistrictId")?.CurrentValue,
                neighborhoodId = SubLocation(resource.Entity, "NeighborhoodId")?.CurrentValue,
            }, async id =>
            {
                // Restrictions, cases and decisions stay exactly as they are. A district of another governorate cannot
                // stay on the row; the decision keeps the old one.
                if (SubLocation(resource.Entity, "DistrictId") is { CurrentValue: int district } entry
                    && !await _db.Districts.AsNoTracking().AnyAsync(d => d.Id == district && d.GovernorateId == command.GovernorateId, ct))
                {
                    entry.CurrentValue = null;
                    SubLocation(resource.Entity, "NeighborhoodId")!.CurrentValue = null;
                }
                _db.Jurisdiction = new JurisdictionContext(JurisdictionChangeActor.Central, scope.ActorId, command.ReasonCode, id);
                GovernorateProperty(resource.Entity).CurrentValue = command.GovernorateId;
            });
    }

    /// <summary>Null for providers and applications, which have no address below the governorate.</summary>
    private Microsoft.EntityFrameworkCore.ChangeTracking.PropertyEntry? SubLocation(object entity, string property) =>
        _db.Entry(entity).Metadata.FindProperty(property) is null ? null : _db.Entry(entity).Property(property);

    private Microsoft.EntityFrameworkCore.ChangeTracking.PropertyEntry GovernorateProperty(object entity) => _db.Entry(entity).Property(entity switch
    {
        Property => nameof(Property.GovernorateId),
        ShortStayListing => nameof(ShortStayListing.GovernorateId),
        Agency => nameof(Agency.GovernorateId),
        ServiceProvider => nameof(ServiceProvider.HeadquartersGovernorateId),
        ServiceProviderApplication => nameof(ServiceProviderApplication.HeadquartersGovernorateId),
        _ => throw new NotSupportedException(entity.GetType().Name),
    });

    // ── Reversal ─────────────────────────────────────────────────────────

    /// <summary>
    /// The original row never changes. The effect is undone only while it is still the state of the resource; if anything
    /// happened since, a new decision is needed instead.
    /// </summary>
    private async Task<PlannedDecision> PlanReverseAsync(ReverseDecisionCommand command, AdminScope.Central scope, CancellationToken ct)
    {
        var original = await _db.AdministrativeDecisions.AsNoTracking().SingleOrDefaultAsync(d => d.Id == command.DecisionId, ct) ?? throw NotFound();
        if (await _db.AdministrativeDecisions.AsNoTracking().AnyAsync(d => d.OverridesDecisionId == original.Id, ct))
            throw new ConflictException("This decision was already reversed.", AdministrationErrorCodes.DecisionAlreadyReversed);

        ModerationCase? decidedCase = null;
        if (original.Action is "listings.no_violation" or "listings.request_correction")
            decidedCase = await _db.ModerationCases.SingleOrDefaultAsync(c => c.Id == original.ResourceId, ct);
        var target = decidedCase?.Target ?? new AdministrativeTarget(original.ResourceType, original.ResourceId);
        var resource = await LoadPartsAsync(target, scope, ct)
            ?? throw new ConflictException("This decision cannot be reversed here.", AdministrationErrorCodes.DecisionNotReversible);

        var state = () => (object)new { reversed = original.Id, originalAction = original.Action };
        ConflictException Superseded() => new("The item changed after this decision. Take a new decision instead.", AdministrationErrorCodes.DecisionSuperseded);

        async Task Apply(Guid id)
        {
            switch (original.Action)
            {
                case "listings.hide":
                    var hidden = (await _restrictions.GetActiveForListingAsync(resource.Listing!.Handle, ct))
                        .SingleOrDefault(r => r.ImposedByDecisionId == original.Id) ?? throw Superseded();
                    await _restrictions.LiftFromListingAsync(resource.Listing.Handle, r => r == hidden, scope.ActorId, id, ct);
                    break;
                case "offices.suspend":
                    var suspended = (await _restrictions.GetActiveAsync(target, ct))
                        .SingleOrDefault(r => r.ImposedByDecisionId == original.Id) ?? throw Superseded();
                    suspended.Lift(id, Now);
                    if ((await _restrictions.GetActiveAsync(target, ct)).Count == 0)
                        await _restrictions.ReleaseOfficeListingsAsync(target.Id, id, ct);
                    break;
                case "providers.suspend":
                    var active = await ProviderRestrictionsAsync((ServiceProvider)resource.Entity, ct);
                    var own = active.SingleOrDefault(r => r.ImposedByDecisionId == original.Id) ?? throw Superseded();
                    if (active.Count == 1) ((ServiceProvider)resource.Entity).Reactivate(Now);
                    own.Lift(id, Now);
                    break;
                case "offices.approve" or "offices.reject":
                    var agency = (Agency)resource.Entity;
                    var outcome = original.Action == "offices.approve" ? AgencyApprovalStatus.Approved : AgencyApprovalStatus.Rejected;
                    if (agency.ApprovalStatus != outcome || await _db.AdministrativeDecisions.AnyAsync(d => d.ResourceId == agency.Id
                            && d.Number > original.Number && (d.Action == "offices.approve" || d.Action == "offices.reject"), ct))
                        throw Superseded();
                    agency.ReopenApproval(Now);
                    break;
                case "listings.no_violation" or "listings.request_correction":
                    if (await OpenCaseAsync(target, ct) is not null) throw Superseded();
                    _cases.OpenManually(target, "DECISION_REVERSED");
                    break;
                default:
                    throw new ConflictException("This kind of decision is changed by a new decision, not reversed.",
                        AdministrationErrorCodes.DecisionNotReversible);
            }
        }

        return new PlannedDecision("decisions.reverse", target.Type, target.Id, resource.GovernorateId, resource.Parties, resource.Entity, state, Apply)
        {
            OverridesDecisionId = original.Id,
        };
    }
}
