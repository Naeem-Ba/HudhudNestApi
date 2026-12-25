using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Administration;

internal sealed class AgencyStandingPolicy : IAgencyStandingPolicy
{
    private readonly AppDbContext _db;

    public AgencyStandingPolicy(AppDbContext db) => _db = db;

    public Task EnsureMayPublishAsync(Guid? agencyId, CancellationToken ct = default) => EnsureMayPublishAsync(_db, agencyId, ct);

    internal static async Task EnsureMayPublishAsync(AppDbContext db, Guid? agencyId, CancellationToken ct)
    {
        if (agencyId is not { } id) return;
        if (await db.Agencies.AsNoTracking().AnyAsync(a => a.Id == id && a.ApprovalStatus == AgencyApprovalStatus.Rejected, ct))
            throw new ConflictException("رفضت الإدارة هذا المكتب، فلا يمكنه نشر إعلانات جديدة ولا ربط إعلان به.", AdministrationErrorCodes.AgencyRejected);
        if (await IsSuspendedAsync(db, id, ct))
            throw Suspended();
    }

    public async Task EnsureNotSuspendedAsync(Guid agencyId, CancellationToken ct = default)
    {
        if (await IsSuspendedAsync(_db, agencyId, ct)) throw Suspended();
    }

    public Task<bool> IsPubliclyVisibleAsync(Guid agencyId, CancellationToken ct = default) =>
        PubliclyVisible(_db, _db.Agencies.AsNoTracking()).AnyAsync(a => a.Id == agencyId, ct);

    /// <summary>The administrative half of "is this office public". The owner's own switch and the plan are separate.</summary>
    internal static IQueryable<Agency> PubliclyVisible(AppDbContext db, IQueryable<Agency> agencies) =>
        agencies.Where(a => a.ApprovalStatus == AgencyApprovalStatus.Approved
            && !db.AdministrativeRestrictions.Any(r => r.AgencyId == a.Id && r.LiftedAt == null));

    private static Task<bool> IsSuspendedAsync(AppDbContext db, Guid agencyId, CancellationToken ct) =>
        db.AdministrativeRestrictions.AsNoTracking().AnyAsync(r => r.AgencyId == agencyId && r.LiftedAt == null, ct);

    private static ConflictException Suspended() =>
        new("علّقت الإدارة هذا المكتب. لا يمكن تنفيذ هذا الإجراء حتى تنهي الإدارة التعليق.", AdministrationErrorCodes.AgencySuspended);
}
