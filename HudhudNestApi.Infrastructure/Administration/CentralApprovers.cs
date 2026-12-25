using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Administration;

/// <summary>Who may count as one of two central approvers, for an access request and for the Admin role alike.</summary>
internal static class CentralApprovers
{
    internal static readonly TimeSpan WaitingPeriod = TimeSpan.FromDays(7);

    /// <summary>
    /// True when one of the two received the Admin role within <see cref="WaitingPeriod"/>. One person could otherwise make
    /// a second account an administrator and approve with it at once; the others were notified and have that time to object.
    /// </summary>
    internal static Task<bool> IsAnyTooNewAsync(AppDbContext db, Guid first, Guid second, DateTime utcNow, CancellationToken ct)
    {
        var since = utcNow - WaitingPeriod;
        const string admin = $"\"{RoleNames.Admin}\"";
        var (one, two) = (first.ToString(), second.ToString());
        return db.AuditLogs.AsNoTracking().AnyAsync(l => l.Action == AuditActions.RoleChanged && l.Timestamp > since
            && l.NewValue != null && l.NewValue.Contains(admin) && (l.OldValue == null || !l.OldValue.Contains(admin))
            && (l.NewValue.Contains(one) || l.NewValue.Contains(two)), ct);
    }

    internal static Task<bool> IsActiveAdministratorAsync(AppDbContext db, Guid userId, CancellationToken ct) =>
        db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && !u.IsBanned
            && db.UserRoles.Any(r => r.UserId == u.Id && db.Roles.Any(x => x.Id == r.RoleId && x.Name == RoleNames.Admin)), ct);
}
