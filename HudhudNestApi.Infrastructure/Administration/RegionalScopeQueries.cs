using System.Linq.Expressions;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Services.Entities;
using HudhudNestApi.Domain.ShortStay.Entities;

namespace HudhudNestApi.Infrastructure.Administration;

/// <summary>
/// The geographic filter, one source per resource, always inside the SQL query. A NULL governorate never equals the
/// scope, so an unclassified resource is invisible to every provincial administrator without a condition to forget.
/// An office's listings follow the LISTING's governorate, and a provider follows its headquarters, not its service area.
/// </summary>
internal static class RegionalScopeQueries
{
    public static IQueryable<Property> InScope(this IQueryable<Property> query, AdminScope scope) =>
        Apply(query, scope, id => p => p.GovernorateId == id);

    public static IQueryable<ShortStayListing> InScope(this IQueryable<ShortStayListing> query, AdminScope scope) =>
        Apply(query, scope, id => l => l.GovernorateId == id);

    public static IQueryable<Agency> InScope(this IQueryable<Agency> query, AdminScope scope) =>
        Apply(query, scope, id => a => a.GovernorateId == id);

    public static IQueryable<ServiceProvider> InScope(this IQueryable<ServiceProvider> query, AdminScope scope) =>
        Apply(query, scope, id => p => p.HeadquartersGovernorateId == id);

    public static IQueryable<ServiceProviderApplication> InScope(this IQueryable<ServiceProviderApplication> query, AdminScope scope) =>
        Apply(query, scope, id => a => a.HeadquartersGovernorateId == id);

    private static IQueryable<T> Apply<T>(IQueryable<T> query, AdminScope scope, Func<int, Expression<Func<T, bool>>> inGovernorate) =>
        scope switch
        {
            AdminScope.Central => query,
            AdminScope.Governorate g => query.Where(inGovernorate(g.GovernorateId)),
            _ => query.Where(_ => false), // An unknown kind of scope sees nothing.
        };
}
