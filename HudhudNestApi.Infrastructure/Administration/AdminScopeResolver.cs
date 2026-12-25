using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Administration;

/// <summary>
/// One database read per request, no cache on purpose: a revoked assignment, a disabled account or a removed second
/// factor stops the very next request, even with a token that is still valid and with Redis down.
/// </summary>
internal sealed class AdminScopeResolver : IAdminScopeResolver
{
    private readonly AppDbContext _db;
    private readonly TimeProvider _clock;
    private readonly RegionalAdministrationOptions _options;

    public AdminScopeResolver(AppDbContext db, TimeProvider clock, IOptionsSnapshot<RegionalAdministrationOptions> options)
    {
        _db = db;
        _clock = clock;
        _options = options.Value;
    }

    public async Task<AdminScope> ResolveAsync(
        Guid userId, AdminPermission permission, bool provincial, MfaEvidence mfa, CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow();
        var role = provincial ? RoleNames.ProvinceAdmin : RoleNames.Admin;

        // The Users set hides disabled accounts, so a disabled one is simply not found.
        var account = await _db.Users.AsNoTracking()
            .Where(u => u.Id == userId && !u.IsBanned)
            .Select(u => new
            {
                u.TwoFactorEnabled,
                HasRole = _db.UserRoles.Any(ur => ur.UserId == u.Id && _db.Roles.Any(r => r.Id == ur.RoleId && r.Name == role)),
            })
            .SingleOrDefaultAsync(ct);
        if (account is null || !account.HasRole)
            throw Deny(AdministrationErrorCodes.PermissionMissing);

        AdminScope scope = new AdminScope.Central(userId);
        if (provincial)
        {
            if (!_options.Enabled || !permission.Provincial)
                throw Deny(AdministrationErrorCodes.PermissionMissing);

            var assignment = await _db.AdministrativeAssignments.AsNoTracking()
                .Where(a => a.UserId == userId && (a.Status == AdministrativeAssignmentStatus.Pending
                    || a.Status == AdministrativeAssignmentStatus.Active || a.Status == AdministrativeAssignmentStatus.Suspended))
                .SingleOrDefaultAsync(ct) ?? throw Deny(AdministrationErrorCodes.AssignmentRequired);

            if (assignment.Status == AdministrativeAssignmentStatus.Suspended)
                throw Deny(AdministrationErrorCodes.AssignmentSuspended);
            if (!assignment.IsEffective(now.UtcDateTime))
                throw Deny(AdministrationErrorCodes.AssignmentInactive);
            if (await _db.Agencies.AsNoTracking().AnyAsync(a => a.OwnerUserId == userId && a.GovernorateId == assignment.GovernorateId, ct))
                throw Deny(AdministrationErrorCodes.AdministratorOwnsLocalOffice);
            scope = new AdminScope.Governorate(userId, assignment.Id, assignment.GovernorateId);
        }

        // Always enforced here, whatever Security:AdminMfa:Mode says.
        if (!account.TwoFactorEnabled || !mfa.Verified)
            throw Deny(AdministrationErrorCodes.MfaRequired);
        if (permission.Mfa == MfaRequirement.Fresh
            && (mfa.VerifiedAt is not { } at || at > now.AddMinutes(1) || now - at > AdminPermissions.MfaFreshness))
            throw Deny(AdministrationErrorCodes.MfaStale);

        return scope;
    }

    private static ForbiddenException Deny(string code) => new("You cannot do this.", code);
}
