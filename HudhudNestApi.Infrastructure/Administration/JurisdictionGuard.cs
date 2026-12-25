using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Investments.Entities;
using HudhudNestApi.Domain.Investments.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Moderation.Enums;
using HudhudNestApi.Domain.Services.Entities;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Administration;

/// <summary>Who is changing governorates in this unit of work. Absent means an ordinary edit by the resource's owner.</summary>
public sealed record JurisdictionContext(JurisdictionChangeActor Actor, Guid? ActorId, string ReasonCode, Guid? DecisionId);

/// <summary>
/// Runs inside every AppDbContext save, so no path, present or future, can move a resource to another governorate without
/// a history row, or move it away from an administrator who has started to deal with it. (The one bulk update that skips
/// the change tracker, merging two places, writes the same rows itself.) Costs nothing when no governorate changes.
/// </summary>
internal static class JurisdictionGuard
{
    private sealed record Move(AdministrativeTarget Target, int? From, int? To, Guid OwnerId, object Entity);

    public static async Task ApplyAsync(AppDbContext db, IReadOnlyList<EntityEntry> entries, DateTime now, CancellationToken ct)
    {
        foreach (var agencyId in entries.Select(PublishingAgency).OfType<Guid>().Distinct().ToList())
            await AgencyStandingPolicy.EnsureMayPublishAsync(db, agencyId, ct);

        foreach (var (agency, governorateId) in entries.Select(SeatOrOwnerChange).OfType<(Agency, int)>().ToList())
            await EnsureOwnerDoesNotAdministerAsync(db, agency, governorateId, ct);

        var moves = entries.Where(e => e.State == EntityState.Modified).Select(MoveOf).OfType<Move>().ToList();
        foreach (var move in moves)
        {
            // A provider's headquarters is never its own to change: without a context it is a central approval.
            var context = db.Jurisdiction ?? (move.Entity is ServiceProvider provider
                ? new JurisdictionContext(JurisdictionChangeActor.Central, provider.UpdatedByUserId, "PROVIDER_APPROVAL", null)
                : null);
            if (context is null)
                await EnsureOwnerMayMoveAsync(db, move, ct);

            db.JurisdictionChanges.Add(JurisdictionChange.Record(
                move.Target, move.From, move.To, context?.ActorId ?? move.OwnerId,
                context?.Actor ?? JurisdictionChangeActor.Owner, context?.ReasonCode ?? "OWNER_EDIT", context?.DecisionId, now));
        }
    }

    /// <summary>
    /// The office a listing is linked to now, drafts included, or that puts a listing or an investment on the site now. Lifting a take-down
    /// is not a new publication, nor is reviving an expired listing, except that a suspended office has none on the site:
    /// the database trigger TR_*_OfficeNotSuspended refuses that on every path.
    /// </summary>
    private static Guid? PublishingAgency(EntityEntry entry)
    {
        if (entry.Entity is InvestmentProject project)
            return project.Status == InvestmentProjectStatus.Published && (entry.State == EntityState.Added
                || (entry.State == EntityState.Modified && entry.Property(nameof(InvestmentProject.Status)).OriginalValue is not InvestmentProjectStatus.Published))
                ? project.OfferingAgencyId : null;
        var (published, takenDownAt, agencyId, expired) = entry.Entity switch
        {
            Property p => (p.IsPublished, entry.Property(nameof(Property.TakenDownAt)).OriginalValue, p.AgencyId,
                entry.State == EntityState.Modified && entry.Property(nameof(Property.Status)).OriginalValue is PropertyStatus.Expired),
            ShortStayListing l => (l.IsPublished, entry.Property(nameof(ShortStayListing.TakenDownAt)).OriginalValue, l.AgencyId, false),
            _ => (false, null, null, false),
        };
        if (agencyId is null) return null;
        if (entry.State == EntityState.Modified && !Equals(entry.Property("AgencyId").OriginalValue, agencyId)) return agencyId;
        if (entry.State == EntityState.Added) return agencyId;
        if (!published || expired) return null;
        if (entry.State != EntityState.Modified || takenDownAt is not null) return null;
        return entry.Property("IsPublished").OriginalValue is false ? agencyId : null;
    }

    private static (Agency, int)? SeatOrOwnerChange(EntityEntry entry) =>
        entry.Entity is Agency { GovernorateId: { } governorateId } agency && (entry.State == EntityState.Added
            || (entry.State == EntityState.Modified && (entry.Property(nameof(Agency.GovernorateId)).IsModified || entry.Property(nameof(Agency.OwnerUserId)).IsModified)))
            ? (agency, governorateId) : null;

    /// <summary>
    /// The owner of an office does not administer the governorate of its seat. The assignment checks that when it starts;
    /// this keeps an office from being opened, handed over or moved there afterwards. AdminScopeResolver checks it once
    /// more on every request, so two changes at the same moment do not get past both.
    /// </summary>
    private static async Task EnsureOwnerDoesNotAdministerAsync(AppDbContext db, Agency agency, int governorateId, CancellationToken ct)
    {
        if (await db.AdministrativeAssignments.AsNoTracking().AnyAsync(a => a.UserId == agency.OwnerUserId && a.GovernorateId == governorateId
                && (a.Status == AdministrativeAssignmentStatus.Pending || a.Status == AdministrativeAssignmentStatus.Active
                    || a.Status == AdministrativeAssignmentStatus.Suspended), ct))
            throw new ConflictException("لا يمكن لمسؤول المحافظة أن يملك مكتبًا مقرّه فيها.", AdministrationErrorCodes.AdministratorOwnsLocalOffice);
    }

    private static Move? MoveOf(EntityEntry entry)
    {
        var (type, id, owner, column) = entry.Entity switch
        {
            Property p => (AdministrativeResourceType.Property, p.Id, p.OwnerId, nameof(Property.GovernorateId)),
            ShortStayListing l => (AdministrativeResourceType.ShortStay, l.Id, l.OwnerId, nameof(ShortStayListing.GovernorateId)),
            Agency a => (AdministrativeResourceType.Agency, a.Id, a.OwnerUserId, nameof(Agency.GovernorateId)),
            ServiceProvider s => (AdministrativeResourceType.ServiceProvider, s.Id, s.UserId, nameof(ServiceProvider.HeadquartersGovernorateId)),
            _ => default,
        };
        if (column is null) return null;
        var property = entry.Property(column);
        var (from, to) = ((int?)property.OriginalValue, (int?)property.CurrentValue);
        return from == to ? null : new Move(new AdministrativeTarget(type, id), from, to, owner, entry.Entity);
    }

    private static async Task EnsureOwnerMayMoveAsync(AppDbContext db, Move move, CancellationToken ct)
    {
        var id = move.Target.Id;
        if (move.Entity is Agency agency)
        {
            if (agency.ApprovalDecidedAt is not null
                || await db.AdministrativeRestrictions.AsNoTracking().AnyAsync(r => r.AgencyId == id && r.LiftedAt == null, ct))
                throw new ConflictException("لا يمكن تغيير محافظة المكتب بعد صدور قرار إداري فيه. تواصل مع الإدارة.",
                    AdministrationErrorCodes.AgencySeatLocked);
            return;
        }

        // Clearing the governorate is not an escape: an unclassified resource goes to the central queue.
        var locked = move.Entity switch
        {
            Property p => p.TakenDownAt is not null && AdministrativeRestrictionService.LegacySource(p.TakenDownReason).Authority != RestrictionAuthority.System,
            ShortStayListing l => l.TakenDownAt is not null && AdministrativeRestrictionService.LegacySource(l.TakenDownReason).Authority != RestrictionAuthority.System,
            _ => false,
        };
        if (!locked)
        {
            var (property, stay) = (move.Target.PropertyId, move.Target.ShortStayListingId);
            // On a listing that is not taken down, an active row is only the remains of an older version.
            var takenDown = move.Entity is Property { TakenDownAt: not null } or ShortStayListing { TakenDownAt: not null };
            locked = takenDown && await db.AdministrativeRestrictions.AsNoTracking().AnyAsync(r => r.LiftedAt == null
                         && r.Authority != RestrictionAuthority.System && r.PropertyId == property && r.ShortStayListingId == stay
                         && r.AgencyId == null && r.ServiceProviderId == null, ct)
                || await db.ModerationCases.AsNoTracking().AnyAsync(c => c.PropertyId == property && c.ShortStayListingId == stay
                         && c.AgencyId == null && c.ServiceProviderId == null
                         && (c.Status == ModerationCaseStatus.InReview || c.Status == ModerationCaseStatus.Referred), ct)
                || await db.ListingReports.AsNoTracking().AnyAsync(r => r.PropertyId == property && r.ShortStayListingId == stay
                         && r.Priority >= ListingReportPriority.High
                         && r.Status != ListingReportStatus.Resolved && r.Status != ListingReportStatus.Dismissed, ct);
        }
        if (locked)
            throw new ConflictException("لا يمكن تغيير محافظة الإعلان ما دام عليه إجراء إداري. تواصل مع الإدارة.",
                AdministrationErrorCodes.LocationLocked);
    }
}
