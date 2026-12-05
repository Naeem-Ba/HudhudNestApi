using Microsoft.Extensions.Options;
using HudhudNestApi.Domain.Leads;

namespace HudhudNestApi.Application.Leads;

/// <summary>
/// The distribution rule of version 1, in one place (used by the first submit and by an administrator's redistribute):
///
///  1. A lead sent from an office's own listing goes to that office alone, when it can take it. Other offices never
///     compete on a listing that belongs to someone else.
///  2. Otherwise the offices come from the place the visitor asked for, strongest match first: the same neighbourhood,
///     then the same district, then the same governorate; an office matches through its own address, any branch, or an
///     area it declared. Neighbouring governorates are used only when fewer than the minimum were found.
///  3. Inside one level offices are ordered by fairness (fewest leads in the last week first), verified before not,
///     and an office flagged for review last, so the same office does not take everything.
///  4. At most <see cref="LeadOptions.MaxOfficesPerLead"/> offices, one assignment each. The lead itself is never copied.
///
/// Inactive, not-listed (plan lapsed), blocked and kind-refusing offices are never chosen; that filter lives in the matcher.
/// </summary>
public sealed class LeadDistributionService
{
    private readonly ILeadRepository _leads;
    private readonly ILeadOfficeMatcher _matcher;
    private readonly IOptions<LeadOptions> _options;

    public LeadDistributionService(ILeadRepository leads, ILeadOfficeMatcher matcher, IOptions<LeadOptions> options)
    {
        _leads = leads;
        _matcher = matcher;
        _options = options;
    }

    /// <summary>Adds the assignments to the context (the caller saves) and returns how many were added.</summary>
    public async Task<int> DistributeAsync(
        PublicLead lead, IReadOnlyCollection<Guid> alreadyAssigned, int? maxOverride, Guid? actorUserId, DateTime utcNow, CancellationToken ct)
    {
        var opts = _options.Value;
        var max = Math.Clamp(maxOverride ?? opts.MaxOfficesPerLead, 1, 20);
        var round = lead.DistributionRounds + 1;
        var matches = new List<LeadOfficeMatch>();

        if (lead.PropertyId is { } propertyId && alreadyAssigned.Count == 0)
        {
            var property = await _leads.GetPropertyInfoAsync(propertyId, ct);
            if (property?.AgencyId is { } listingOffice
                && await _matcher.CanReceiveAsync(listingOffice, lead.Kind, ct))
            {
                matches.Add(new LeadOfficeMatch(listingOffice, LeadMatchLevel.ListingOffice));
            }
        }

        if (matches.Count == 0 && lead.GovernorateId is { } governorateId)
        {
            matches.AddRange(await _matcher.MatchAsync(
                new LeadMatchRequest(lead.Kind, governorateId, lead.DistrictId, lead.NeighborhoodId),
                alreadyAssigned, max, opts.MinimumCoverage, ct));
        }

        var rank = 1;
        foreach (var match in matches.Take(max))
        {
            await _leads.AddAssignmentAsync(
                LeadAssignment.Create(lead.Id, match.AgencyId, match.Level, rank++, round, actorUserId, utcNow), ct);
        }

        var added = Math.Min(matches.Count, max);
        lead.MarkDistributed(added, utcNow);
        return added;
    }
}
