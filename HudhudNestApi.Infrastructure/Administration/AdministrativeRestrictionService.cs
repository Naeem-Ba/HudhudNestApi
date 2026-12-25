using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Administration;

/// <summary>The take-down columns the two kinds of listing share, so one implementation serves both.</summary>
public sealed record ListingHandle(
    AdministrativeTarget Target, Guid OwnerId, Func<bool> IsPublished, Func<DateTime?> TakenDownAt, Func<string?> TakenDownReason,
    Action<Guid, string> TakeDown, Action<Guid, string> Reassign, Action<bool> Restore)
{
    public static ListingHandle For(Property p) => new(
        new(AdministrativeResourceType.Property, p.Id), p.OwnerId, () => p.IsPublished, () => p.TakenDownAt, () => p.TakenDownReason,
        p.TakeDown, p.ReassignTakeDown, p.RestoreFromTakeDown);

    public static ListingHandle For(ShortStayListing l) => new(
        new(AdministrativeResourceType.ShortStay, l.Id), l.OwnerId, () => l.IsPublished, () => l.TakenDownAt, () => l.TakenDownReason,
        l.TakeDown, l.ReassignTakeDown, l.RestoreFromTakeDown);
}

/// <summary>
/// The single place where a listing goes off the site or comes back. A listing is taken down exactly while at least one
/// restriction is active; it comes back when the last one is lifted, and only if it was public before the first one.
/// </summary>
public sealed class AdministrativeRestrictionService : IAdministrativeRestrictionService
{
    private readonly AppDbContext _db;
    private readonly TimeProvider _clock;

    public AdministrativeRestrictionService(AppDbContext db, TimeProvider clock)
    {
        _db = db;
        _clock = clock;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    public async Task<IReadOnlyList<AdministrativeRestriction>> GetActiveAsync(AdministrativeTarget target, CancellationToken ct = default)
    {
        await Query(target).Where(r => r.LiftedAt == null).LoadAsync(ct);
        // Rows added or lifted earlier in this unit of work count too.
        return [.. _db.AdministrativeRestrictions.Local
            .Where(r => r.IsActive && r.PropertyId == target.PropertyId && r.ShortStayListingId == target.ShortStayListingId
                && r.AgencyId == target.AgencyId && r.ServiceProviderId == target.ServiceProviderId)
            .OrderBy(r => r.ImposedAt)];
    }

    public async Task OwnerHidAsync(AdministrativeTarget target, CancellationToken ct = default)
    {
        foreach (var restriction in await GetActiveAsync(target, ct))
            restriction.OwnerHidMeanwhile();
    }

    /// <summary>
    /// The active restrictions of a listing. A take-down made by an API version that did not write rows yet is adopted
    /// here, so it has the same protection as a new one without a second reconciliation run. The other way round, rows of
    /// a listing that such a version has already brought back are closed, or nobody could take it down again.
    /// </summary>
    public async Task<IReadOnlyList<AdministrativeRestriction>> GetActiveForListingAsync(ListingHandle listing, CancellationToken ct)
    {
        var active = await GetActiveAsync(listing.Target, ct);
        if (listing.TakenDownAt() is not { } since)
        {
            await CloseOutdatedAsync(listing.Target, active, ct);
            return [];
        }
        if (active.Count > 0) return active;

        var (authority, code) = LegacySource(listing.TakenDownReason());
        var adopted = AdministrativeRestriction.Impose(listing.Target, RestrictionKind.Hidden, authority, code,
            decisionId: null, wasPublishedBefore: null, since, isLegacy: true);
        _db.AdministrativeRestrictions.Add(adopted);
        return [adopted];
    }

    /// <summary>
    /// Ends rows whose effect is gone from the resource itself. Written at once, in the caller's transaction: the unique
    /// index allows a new row of the same authority only when the old one is closed first.
    /// </summary>
    public async Task CloseOutdatedAsync(AdministrativeTarget target, IReadOnlyList<AdministrativeRestriction> outdated, CancellationToken ct)
    {
        if (outdated.Count == 0) return;
        await Query(target).Where(r => r.LiftedAt == null).ExecuteUpdateAsync(s => s.SetProperty(r => r.LiftedAt, Now), ct);
        foreach (var restriction in outdated)
            _db.Entry(restriction).State = EntityState.Detached;
    }

    public static (RestrictionAuthority Authority, string Code) LegacySource(string? reason) => reason switch
    {
        Property.AgencyPlanExpiredTakeDownReason => (RestrictionAuthority.System, DecisionReasonCodes.PlanExpired),
        Property.AccountDisabledTakeDownReason => (RestrictionAuthority.System, DecisionReasonCodes.AccountDisabled),
        Property.AgencySuspendedTakeDownReason => (RestrictionAuthority.System, DecisionReasonCodes.AgencySuspended),
        _ => (RestrictionAuthority.Central, DecisionReasonCodes.LegacyTakeDown),
    };

    public async Task ImposeOnListingAsync(
        ListingHandle listing, RestrictionAuthority authority, string reasonCode, string ownerText, Guid actorId,
        Guid? decisionId, CancellationToken ct)
    {
        var active = await GetActiveForListingAsync(listing, ct);
        var wasPublished = active.Count == 0 ? listing.IsPublished() : PublishedBefore(active);

        _db.AdministrativeRestrictions.Add(AdministrativeRestriction.Impose(
            listing.Target, RestrictionKind.Hidden, authority, reasonCode, decisionId, wasPublished, Now));

        if (active.Count == 0)
            listing.TakeDown(actorId, ownerText);
        else if (Rank(authority) > active.Max(r => Rank(r.Authority)))
            listing.Reassign(actorId, ownerText); // The owner reads the strongest reason.
    }

    /// <param name="stayUnpublished">The listing does not return to the site by itself, now or when what is left is lifted.</param>
    public async Task LiftFromListingAsync(
        ListingHandle listing, Func<AdministrativeRestriction, bool> which, Guid actorId, Guid? decisionId, CancellationToken ct,
        bool stayUnpublished = false)
    {
        var active = await GetActiveForListingAsync(listing, ct);
        var lifted = active.Where(which).ToList();
        if (lifted.Count == 0) return;

        var wasPublished = PublishedBefore(active);
        foreach (var restriction in lifted)
            restriction.Lift(decisionId, Now);

        var remaining = active.Except(lifted).ToList();
        if (stayUnpublished)
        {
            wasPublished = false; // The lifted row itself keeps what the listing was before.
            foreach (var restriction in remaining) restriction.OwnerHidMeanwhile();
        }
        if (remaining.Count == 0)
        {
            // Null means an old take-down that never recorded it; those always came back published, and still do.
            listing.Restore(wasPublished ?? true);
            return;
        }

        var strongest = remaining.MaxBy(r => Rank(r.Authority))!;
        if (Rank(strongest.Authority) < active.Max(r => Rank(r.Authority)))
            listing.Reassign(actorId, await OwnerTextAsync(strongest, ct));
    }

    public async Task ImposeSystemAsync(ListingHandle listing, string reasonCode, CancellationToken ct)
    {
        var active = await GetActiveForListingAsync(listing, ct);
        if (active.Any(r => r.Authority == RestrictionAuthority.System && r.ReasonCode == reasonCode)) return;
        await ImposeOnListingAsync(listing, RestrictionAuthority.System, reasonCode, SystemText(reasonCode), listing.OwnerId, null, ct);
    }

    public Task LiftSystemAsync(ListingHandle listing, string reasonCode, CancellationToken ct) =>
        LiftFromListingAsync(listing, r => r.Authority == RestrictionAuthority.System && r.ReasonCode == reasonCode, listing.OwnerId, null, ct);

    /// <summary>
    /// Hides every listing linked to a suspended office, wherever the listing is, and remembers what each one was. The
    /// office's row is locked first: a listing that is being published at this moment is either seen here or refused by
    /// the trigger. Drafts need nothing, because a suspended office publishes none.
    /// </summary>
    public async Task<int> HideOfficeListingsAsync(Guid agencyId, Guid decisionId, CancellationToken ct)
    {
        await _db.Database.ExecuteSqlAsync($"""SELECT 1 FROM "Agencies" WHERE "Id" = {agencyId} FOR NO KEY UPDATE""", ct);
        var count = 0;
        foreach (var listing in await OfficeListingsAsync(agencyId, p => p.IsPublished || p.TakenDownAt != null, l => l.IsPublished || l.TakenDownAt != null, ct))
        {
            var active = await GetActiveForListingAsync(listing, ct);
            if (active.Any(r => r.ReasonCode == DecisionReasonCodes.AgencySuspended)) continue;
            await ImposeOnListingAsync(listing, RestrictionAuthority.System, DecisionReasonCodes.AgencySuspended,
                Property.AgencySuspendedTakeDownReason, listing.OwnerId, decisionId, ct);
            count++;
        }
        return count;
    }

    /// <summary>
    /// The suspension is over. Its restriction goes, every other one stays, and nothing is published: the owner publishes
    /// each listing again through the ordinary checks.
    /// </summary>
    public async Task<int> ReleaseOfficeListingsAsync(Guid agencyId, Guid decisionId, CancellationToken ct)
    {
        const string code = DecisionReasonCodes.AgencySuspended;
        var listings = await OfficeListingsAsync(agencyId,
            p => _db.AdministrativeRestrictions.Any(r => r.PropertyId == p.Id && r.LiftedAt == null && r.ReasonCode == code),
            l => _db.AdministrativeRestrictions.Any(r => r.ShortStayListingId == l.Id && r.LiftedAt == null && r.ReasonCode == code), ct);
        foreach (var listing in listings)
            await LiftFromListingAsync(listing, r => r.ReasonCode == code, listing.OwnerId, decisionId, ct, stayUnpublished: true);
        return listings.Count;
    }

    private async Task<IReadOnlyList<ListingHandle>> OfficeListingsAsync(
        Guid agencyId, Expression<Func<Property, bool>> properties, Expression<Func<ShortStayListing, bool>> stays, CancellationToken ct) =>
    [
        .. (await _db.Properties.Where(p => p.AgencyId == agencyId).Where(properties).OrderBy(p => p.Id).ToListAsync(ct)).Select(ListingHandle.For),
        .. (await _db.ShortStayListings.Where(l => l.AgencyId == agencyId).Where(stays).OrderBy(l => l.Id).ToListAsync(ct)).Select(ListingHandle.For),
    ];

    private static bool? PublishedBefore(IReadOnlyList<AdministrativeRestriction> active) =>
        active.Any(r => r.WasPublishedBefore == false) ? false : active.All(r => r.WasPublishedBefore is null) ? null : true;

    private static int Rank(RestrictionAuthority authority) => authority switch
    {
        RestrictionAuthority.Central => 3,
        RestrictionAuthority.Provincial => 2,
        _ => 1,
    };

    private static string SystemText(string reasonCode) => reasonCode switch
    {
        DecisionReasonCodes.PlanExpired => Property.AgencyPlanExpiredTakeDownReason,
        DecisionReasonCodes.AgencySuspended => Property.AgencySuspendedTakeDownReason,
        _ => Property.AccountDisabledTakeDownReason,
    };

    private async Task<string> OwnerTextAsync(AdministrativeRestriction restriction, CancellationToken ct)
    {
        if (restriction.Authority == RestrictionAuthority.System) return SystemText(restriction.ReasonCode);
        var text = await _db.AdministrativeDecisionReasons.AsNoTracking()
            .Where(r => r.DecisionId == restriction.ImposedByDecisionId).Select(r => r.ReasonText).SingleOrDefaultAsync(ct);
        return string.IsNullOrWhiteSpace(text) ? restriction.ReasonCode
            : text.Length > Property.MaxTakeDownReasonLength ? text[..Property.MaxTakeDownReasonLength] : text;
    }

    private IQueryable<AdministrativeRestriction> Query(AdministrativeTarget target) => target.Type switch
    {
        AdministrativeResourceType.Property => _db.AdministrativeRestrictions.Where(r => r.PropertyId == target.Id),
        AdministrativeResourceType.ShortStay => _db.AdministrativeRestrictions.Where(r => r.ShortStayListingId == target.Id),
        AdministrativeResourceType.Agency => _db.AdministrativeRestrictions.Where(r => r.AgencyId == target.Id),
        AdministrativeResourceType.ServiceProvider => _db.AdministrativeRestrictions.Where(r => r.ServiceProviderId == target.Id),
        _ => throw new ArgumentOutOfRangeException(nameof(target)),
    };
}
