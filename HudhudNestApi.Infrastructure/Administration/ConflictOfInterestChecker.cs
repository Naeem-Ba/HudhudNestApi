using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Administration;

/// <summary>Everyone and everything a decision touches, read from the resource's own row.</summary>
internal sealed record InterestedParties(
    AdministrativeResourceType Type, Guid ResourceId, Guid? OwnerId = null, Guid? AgentId = null, Guid? AgencyId = null,
    Guid? ProviderUserId = null, Guid? ProviderAgencyId = null, Guid? ReporterId = null, Guid? RequesterId = null,
    Guid? PropertyId = null, Guid? ServiceProviderId = null);

/// <summary>
/// Finds relations between an administrator and a resource on live data. One relation is enough to refuse. Relations the
/// platform has no data for (family, cash, an unregistered partner, a former office owner) are NOT detected; a shared
/// phone or email address is deliberately not compared, because that needs a privacy decision first.
/// </summary>
internal sealed class ConflictOfInterestChecker
{
    public const string ListingOwner = "LISTING_OWNER";
    public const string ListingAgent = "LISTING_AGENT";
    public const string AgencyOwner = "AGENCY_OWNER";
    public const string AgencyMember = "AGENCY_MEMBER";
    public const string SameAgencyOwner = "SAME_AGENCY_OWNER";
    public const string ProviderOwner = "PROVIDER_OWNER";
    public const string ProviderAgency = "PROVIDER_AGENCY";
    public const string ReportParty = "REPORT_PARTY";
    public const string ServiceParty = "SERVICE_PARTY";
    public const string ReferralPair = "REFERRAL_PAIR";
    public const string InvestmentParty = "INVESTMENT_PARTY";
    public const string PastInvitation = "PAST_INVITATION";
    public const string EarlierReferral = "EARLIER_REFERRAL";

    private readonly AppDbContext _db;

    public ConflictOfInterestChecker(AppDbContext db) => _db = db;

    public async Task<IReadOnlyList<string>> FindAsync(Guid actorId, InterestedParties parties, CancellationToken ct)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);

        // The offices the administrator owns or belongs to now.
        var ownAgencies = await _db.Agencies.AsNoTracking().Where(a => a.OwnerUserId == actorId).Select(a => a.Id).ToListAsync(ct);
        var memberOf = await _db.UserAccounts.AsNoTracking().Where(u => u.Id == actorId).Select(u => u.AgencyId).SingleOrDefaultAsync(ct);
        var actorAgencies = ownAgencies.Concat(memberOf is { } m ? [m] : Array.Empty<Guid>()).Distinct().ToList();

        if (parties.OwnerId == actorId) found.Add(ListingOwner);
        if (parties.AgentId == actorId) found.Add(ListingAgent);
        if (parties.ProviderUserId == actorId) found.Add(ProviderOwner);
        if (parties.ReporterId == actorId) found.Add(ReportParty);
        if (parties.RequesterId == actorId) found.Add(ServiceParty);
        // Someone who reported this listing may not decide about it either, whether or not the command names the report.
        if (parties.Type is AdministrativeResourceType.Property or AdministrativeResourceType.ShortStay
            && await _db.ListingReports.AsNoTracking().AnyAsync(r => r.ReporterUserId == actorId
                && (r.PropertyId == parties.ResourceId || r.ShortStayListingId == parties.ResourceId), ct))
            found.Add(ReportParty);
        if (parties.AgencyId is { } agencyId)
        {
            if (ownAgencies.Contains(agencyId)) found.Add(AgencyOwner);
            if (memberOf == agencyId) found.Add(AgencyMember);
        }
        if (parties.ProviderAgencyId is { } providerAgency && actorAgencies.Contains(providerAgency)) found.Add(ProviderAgency);

        // The people on the other side: the listing's owner and agent, the provider, and whoever owns the office.
        var people = new[] { parties.OwnerId, parties.AgentId, parties.ProviderUserId }.OfType<Guid>().ToList();
        if (parties.AgencyId is { } office)
            people.AddRange(await _db.Agencies.AsNoTracking().Where(a => a.Id == office).Select(a => a.OwnerUserId).ToListAsync(ct));
        people = people.Where(p => p != actorId).Distinct().ToList();

        var theirAgencies = people.Count == 0 ? [] : await _db.UserAccounts.AsNoTracking()
            .Where(u => people.Contains(u.Id) && u.AgencyId != null).Select(u => u.AgencyId!.Value).Distinct().ToListAsync(ct);
        if (theirAgencies.Exists(actorAgencies.Contains)) found.Add(SameAgencyOwner);

        if (people.Count > 0 && await _db.Referrals.AsNoTracking().AnyAsync(r =>
                (r.ReferrerUserId == actorId && people.Contains(r.ReferredUserId))
                || (r.ReferredUserId == actorId && people.Contains(r.ReferrerUserId)), ct))
            found.Add(ReferralPair);

        if (parties.PropertyId is { } propertyId && await _db.InvestmentProjects.AsNoTracking().AnyAsync(p =>
                p.PropertyId == propertyId && (p.OwnerUserId == actorId || p.CreatedByUserId == actorId
                    || (p.OfferingAgencyId != null && actorAgencies.Contains(p.OfferingAgencyId.Value))), ct))
            found.Add(InvestmentParty);

        var offices = theirAgencies.Concat(new[] { parties.AgencyId, parties.ProviderAgencyId }.OfType<Guid>()).Distinct().ToList();
        if (offices.Count > 0 && await _db.AgencyInvitations.AsNoTracking().AnyAsync(i =>
                offices.Contains(i.AgencyId)
                && (i.InviterUserId == actorId || (i.TargetUserId == actorId && i.Status == AgencyInvitationStatus.Accepted)), ct))
            found.Add(PastInvitation);

        // Once referred, never decided by the same person again, whether the referral is still open or was resolved, and
        // whether it named this resource or the office or provider behind it.
        if (await _db.ConflictOfInterestReferrals.AsNoTracking().AnyAsync(r => r.UserId == actorId && (
                (r.ResourceType == parties.Type && r.ResourceId == parties.ResourceId)
                || (r.ResourceType == AdministrativeResourceType.Agency && r.ResourceId == parties.AgencyId)
                || (r.ResourceType == AdministrativeResourceType.ServiceProvider && r.ResourceId == parties.ServiceProviderId)), ct))
            found.Add(EarlierReferral);

        return [.. found.Order(StringComparer.Ordinal)];
    }

    /// <summary>Interests a candidate already has inside a governorate, for the assignment record.</summary>
    public async Task<IReadOnlyList<string>> FindLocalInterestsAsync(Guid userId, int governorateId, CancellationToken ct)
    {
        var found = new List<string>();
        var memberOf = await _db.UserAccounts.AsNoTracking().Where(u => u.Id == userId).Select(u => u.AgencyId).SingleOrDefaultAsync(ct);
        if (await _db.Agencies.AsNoTracking().AnyAsync(a => a.OwnerUserId == userId && a.GovernorateId == governorateId, ct))
            found.Add(AgencyOwner);
        else if (memberOf is { } m && await _db.Agencies.AsNoTracking().AnyAsync(a => a.Id == m && a.GovernorateId == governorateId, ct))
            found.Add(AgencyMember);
        if (await _db.ServiceProviders.AsNoTracking().AnyAsync(p => p.UserId == userId
                && (p.HeadquartersGovernorateId == governorateId || p.CoverageGovernorateIds.Contains(governorateId)), ct))
            found.Add(ProviderOwner);
        if (await _db.Properties.AsNoTracking().AnyAsync(p => (p.OwnerId == userId || p.AgentId == userId) && p.GovernorateId == governorateId, ct)
            || await _db.ShortStayListings.AsNoTracking().AnyAsync(l => l.OwnerId == userId && l.GovernorateId == governorateId, ct))
            found.Add(ListingOwner);
        return found;
    }
}
