using HudhudNestApi.Domain.Investments.Entities;
using HudhudNestApi.Domain.Investments.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Agencies;

/// <summary>
/// What "an active listing of an office" means, written ONCE. The directory card, the office page, the admin
/// list, the directory's deal filter and the "most listings" ordering all read these three queries, so the
/// number a visitor sees cannot differ between screens.
///
/// A listing is active when the public can open it right now:
/// <list type="bullet">
/// <item>Sale / rent: <see cref="Property.OnMarket"/> - published, Available or Reserved, inside its publication
/// window (soft-deleted rows are removed by the global query filter; an administrative take-down unpublishes).</item>
/// <item>Short stay: published (soft delete is filtered; a take-down unpublishes).</item>
/// <item>Investment: Published project whose property is not taken down and not deleted - the rule of the
/// public investment list (<c>InvestmentProjectRepository.GetPublishedListAsync</c>) - attributed to the office
/// that OFFERS it (<see cref="InvestmentProject.OfferingAgencyId"/>), not to whoever owns the property.</item>
/// </list>
/// This is the PUBLIC definition. The plan quota (<c>ActiveListingCounter</c>) deliberately counts something else:
/// the seats an owner occupies (drafts and unpublished listings included), which is why the two numbers differ.
/// </summary>
internal static class OfficeListingRules
{
    /// <summary>Sale and rent listings on the market as of <paramref name="asOfUtc"/>.</summary>
    public static IQueryable<Property> LiveProperties(AppDbContext db, DateTime asOfUtc)
        => db.Properties.Where(Property.OnMarket(asOfUtc));

    public static IQueryable<ShortStayListing> LiveShortStays(AppDbContext db)
        => db.ShortStayListings.Where(listing => listing.IsPublished);

    public static IQueryable<InvestmentProject> LiveInvestments(AppDbContext db)
        => db.InvestmentProjects.Where(project =>
            project.Status == InvestmentProjectStatus.Published
            && db.Properties.Any(property => property.Id == project.PropertyId && property.TakenDownAt == null)
            // An office that administration suspended offers nothing in public; its projects come back with it.
            && !db.AdministrativeRestrictions.Any(r => r.AgencyId != null && r.AgencyId == project.OfferingAgencyId && r.LiftedAt == null));
}
