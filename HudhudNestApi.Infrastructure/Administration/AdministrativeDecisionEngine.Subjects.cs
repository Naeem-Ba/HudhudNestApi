using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Domain.Administration.Enums;

namespace HudhudNestApi.Infrastructure.Administration;

// Conflict of interest on the older administration endpoints whose id is not a regional resource.
internal sealed partial class AdministrativeDecisionEngine
{
    public async Task EnsureNoConflictAsync(
        CentralSubject subject, Guid id, string action, Guid centralActorId, bool ownRightAllowed, CancellationToken ct)
    {
        AdministrativeResourceType? regional = subject switch
        {
            CentralSubject.Agency => AdministrativeResourceType.Agency,
            CentralSubject.ListingReport => AdministrativeResourceType.ListingReport,
            CentralSubject.ProviderApplication => AdministrativeResourceType.ProviderApplication,
            _ => null,
        };
        if (regional is { } type)
        {
            await EnsureNoConflictAsync(type, id, action, centralActorId, ct);
            return;
        }

        var tracking = _db.ChangeTracker.QueryTrackingBehavior;
        _db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        InterestedParties? conflicting = null;
        IReadOnlyList<string> relations = [];
        try
        {
            var parties = await FindSubjectPartiesAsync(subject, id, ct);
            if (ownRightAllowed && parties.Exists(p => p.OwnerId == centralActorId || p.RequesterId == centralActorId || p.ProviderUserId == centralActorId))
                return;
            foreach (var candidate in parties)
            {
                relations = await _conflicts.FindAsync(centralActorId, candidate, ct);
                if (relations.Count == 0) continue;
                conflicting = candidate;
                break;
            }
        }
        finally
        {
            _db.ChangeTracker.QueryTrackingBehavior = tracking;
        }
        if (conflicting is null) return;

        // Payments and requests stay in their own queue for another administrator; what a province also decides about gets
        // a referral, so that the same person cannot decide it there either.
        if (conflicting.ResourceId != Guid.Empty)
            await RecordConflictAsync(new ConflictOfInterestException(conflicting.Type, conflicting.ResourceId, relations, action),
                new AdminScope.Central(centralActorId));
        else
            _logger.LogWarning("CENTRAL_CONFLICT_REFUSED. ActorId={ActorId}, Subject={Subject}, SubjectId={SubjectId}, Action={Action}, Relations={Relations}",
                centralActorId, subject, id, action, string.Join(',', relations));
        throw Conflicted();
    }

    /// <summary>Everybody behind the subject; empty when it is gone, because then the command answers "not found" itself.</summary>
    private async Task<List<InterestedParties>> FindSubjectPartiesAsync(CentralSubject subject, Guid id, CancellationToken ct)
    {
        switch (subject)
        {
            case CentralSubject.Property:
                return await ResourceAsync(AdministrativeResourceType.Property, id, ct);
            case CentralSubject.User:
                return await PersonAsync(id, ct);
            case CentralSubject.PaymentOrder:
                return await OrderAsync(id, ct);
            case CentralSubject.PaymentRefund:
                var order = await _db.PaymentRefunds.Where(r => r.Id == id).Select(r => (Guid?)r.OrderId).SingleOrDefaultAsync(ct);
                return order is { } orderId ? await OrderAsync(orderId, ct) : [];
            case CentralSubject.PlanRequest:
                return await PersonAsync(await _db.PlanRequests.Where(r => r.Id == id).Select(r => (Guid?)r.UserId).SingleOrDefaultAsync(ct), ct);
            case CentralSubject.ExtraListingRequest:
                return await PersonAsync(await _db.ExtraListingRequests.Where(r => r.Id == id).Select(r => (Guid?)r.UserId).SingleOrDefaultAsync(ct), ct);
            case CentralSubject.ListingFee:
                var listing = await _db.Transactions.Where(t => t.Id == id).Select(t => (Guid?)t.PropertyId).SingleOrDefaultAsync(ct);
                return listing is { } propertyId ? await ResourceAsync(AdministrativeResourceType.Property, propertyId, ct) : [];
            case CentralSubject.InvestmentProject:
                return await ProjectAsync(id, ct);
            case CentralSubject.ServiceRequest:
                var request = await _db.ServiceRequests.Where(r => r.Id == id)
                    .Select(r => new { r.RequesterId, r.PropertyId, r.ServiceProviderId }).SingleOrDefaultAsync(ct);
                return request is null ? [] :
                [
                    Nameless with { RequesterId = request.RequesterId, OwnerId = request.RequesterId },
                    .. (await ResourceAsync(AdministrativeResourceType.ServiceProvider, request.ServiceProviderId, ct)).Select(Unnamed),
                    .. (await ResourceAsync(AdministrativeResourceType.Property, request.PropertyId, ct)).Select(Unnamed),
                ];
            case CentralSubject.PropertyReview:
                var review = await _db.PropertyReviews.Where(r => r.Id == id).Select(r => new { r.ReviewerId, r.PropertyId }).SingleOrDefaultAsync(ct);
                return review is null ? [] :
                [
                    Nameless with { RequesterId = review.ReviewerId },
                    .. (await ResourceAsync(AdministrativeResourceType.Property, review.PropertyId, ct)).Select(p => Unnamed(p) with { OwnerId = null, AgentId = p.OwnerId }),
                ];
            case CentralSubject.PublicLead:
                var lead = await _db.PublicLeads.Where(l => l.Id == id).Select(l => new { l.UserId, l.PropertyId }).SingleOrDefaultAsync(ct);
                if (lead is null) return [];
                return
                [
                    .. await PersonAsync(lead.UserId, ct),
                    .. lead.PropertyId is { } wanted ? (await ResourceAsync(AdministrativeResourceType.Property, wanted, ct)).Select(Unnamed) : [],
                ];
            case CentralSubject.Referral:
                var pair = await _db.Referrals.Where(r => r.Id == id).Select(r => new { r.ReferrerUserId, r.ReferredUserId }).SingleOrDefaultAsync(ct);
                return pair is null ? [] : [.. await PersonAsync(pair.ReferrerUserId, ct), .. await PersonAsync(pair.ReferredUserId, ct)];
            default:
                throw new ArgumentOutOfRangeException(nameof(subject), subject, null);
        }
    }

    private static readonly InterestedParties Nameless = new(AdministrativeResourceType.Assignment, Guid.Empty);

    /// <summary>The people of a resource without the resource: refused here, but its own decisions are judged on their own.</summary>
    private static InterestedParties Unnamed(InterestedParties parties) =>
        parties with { Type = Nameless.Type, ResourceId = Guid.Empty };

    private async Task<List<InterestedParties>> ResourceAsync(AdministrativeResourceType type, Guid id, CancellationToken ct) =>
        await FindPartiesAsync(type, id, ct) is { } parties ? [parties] : [];

    private async Task<List<InterestedParties>> PersonAsync(Guid? userId, CancellationToken ct)
    {
        if (userId is not { } id) return [];
        var member = await _db.UserAccounts.Where(u => u.Id == id).Select(u => u.AgencyId).SingleOrDefaultAsync(ct);
        var owned = await _db.Agencies.Where(a => a.OwnerUserId == id).Select(a => (Guid?)a.Id).ToListAsync(ct);
        return
        [
            Nameless with { OwnerId = id },
            .. owned.Append(member).OfType<Guid>().Distinct().Select(agency => Nameless with { OwnerId = id, AgencyId = agency }),
        ];
    }

    private async Task<List<InterestedParties>> OrderAsync(Guid orderId, CancellationToken ct)
    {
        var order = await _db.PaymentOrders.Where(o => o.Id == orderId).Select(o => new { o.UserId, o.PropertyId }).SingleOrDefaultAsync(ct);
        if (order is null) return [];
        return
        [
            .. await PersonAsync(order.UserId, ct),
            .. order.PropertyId is { } propertyId ? (await ResourceAsync(AdministrativeResourceType.Property, propertyId, ct)).Select(Unnamed) : [],
        ];
    }

    /// <summary>
    /// The property's people and the offering office. The project's own OwnerUserId is whoever drafted it, often an
    /// administrator doing their job: that person may finish the draft, and InvestmentOfferingGate keeps them from
    /// approving it.
    /// </summary>
    private async Task<List<InterestedParties>> ProjectAsync(Guid id, CancellationToken ct)
    {
        var project = await _db.InvestmentProjects.Where(p => p.Id == id)
            .Select(p => new { p.PropertyId, p.OfferingAgencyId }).SingleOrDefaultAsync(ct);
        if (project is null) return [];
        return
        [
            .. (await ResourceAsync(AdministrativeResourceType.Property, project.PropertyId, ct)).Select(p => Unnamed(p) with { PropertyId = null }),
            .. project.OfferingAgencyId is { } office ? (await ResourceAsync(AdministrativeResourceType.Agency, office, ct)).Select(Unnamed) : [],
        ];
    }
}
