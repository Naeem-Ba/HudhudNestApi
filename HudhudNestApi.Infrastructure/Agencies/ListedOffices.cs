using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Users.Enums;
using HudhudNestApi.Infrastructure.Administration;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Plans;

namespace HudhudNestApi.Infrastructure.Agencies;

/// <summary>
/// The one definition of an office that is "listed": active, owner not deleted, owner's plan current or ended less than
/// the grace period ago. The offices directory and the lead distribution both use it, so an office that is hidden from the
/// public directory never receives new leads either.
/// </summary>
public static class ListedOffices
{
    public static IQueryable<Agency> Query(AppDbContext db, DateTime nowUtc)
    {
        var cutoff = nowUtc - AgencyPlanSuspensionHostedService.GracePeriod;
        return from agency in AgencyStandingPolicy.PubliclyVisible(db, db.Agencies.AsNoTracking())
               join owner in db.UserAccounts.AsNoTracking() on agency.OwnerUserId equals owner.Id
               where agency.IsActive
                     && !owner.IsDeleted
                     && owner.PlanId != null
                     && owner.PlanStatus == PlanStatus.Active
                     && (owner.PlanExpiresAt == null || owner.PlanExpiresAt > cutoff)
               select agency;
    }
}
