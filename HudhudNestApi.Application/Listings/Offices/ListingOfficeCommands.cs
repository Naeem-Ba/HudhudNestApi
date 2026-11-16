using FluentValidation.Results;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Interfaces;
using HudhudNestApi.Domain.Enums;
using MediatR;

namespace HudhudNestApi.Application.Listings.Offices;

/// <summary>Stable codes the client translates (messages are Arabic only).</summary>
public static class ListingOfficeCodes
{
    public const string BranchInvalid = "LISTING_BRANCH_INVALID";
    public const string NoOffice = "LISTING_NO_OFFICE";
    public const string NotOfficeMember = "LISTING_NOT_OFFICE_MEMBER";
    public const string OfficeInactive = "LISTING_OFFICE_INACTIVE";
    public const string AlreadyLinked = "LISTING_ALREADY_LINKED_TO_OFFICE";
}

/// <summary>The one check every path that sets a listing's branch goes through.</summary>
public static class ListingBranchRule
{
    /// <summary>
    /// Refuses (422 on <c>AgencyBranchId</c>) a branch that is not a current branch of <paramref name="agencyId"/>.
    /// A branch of another office is reported exactly like an unknown id, so ids of other offices cannot be probed.
    /// </summary>
    public static async Task EnsureBranchOfAsync(
        IAgencyRepository agencies, Guid? agencyId, Guid branchId, CancellationToken ct)
    {
        if (agencyId is { } id && branchId != Guid.Empty && await agencies.IsCurrentBranchOfAsync(id, branchId, ct))
            return;

        throw new ValidationException(new[]
        {
            new ValidationFailure("AgencyBranchId", "الفرع المختار ليس من فروع مكتب هذا الإعلان.")
            {
                ErrorCode = ListingOfficeCodes.BranchInvalid,
            },
        });
    }
}

/// <summary>
/// Sets (or clears, with null) the branch a listing is handled from. The listing's owner only, and only while they still
/// belong to the office the listing is published under: a former member cannot keep moving listings between that
/// office's branches. Clearing is always allowed to the owner.
/// </summary>
public sealed record SetPropertyBranchCommand(Guid PropertyId, Guid RequestingUserId, Guid? BranchId) : IRequest<Unit>;

public sealed class SetPropertyBranchCommandHandler : IRequestHandler<SetPropertyBranchCommand, Unit>
{
    private readonly IPropertyOwnershipService _ownership;
    private readonly IAgencyRepository _agencies;
    private readonly IUnitOfWork _uow;

    public SetPropertyBranchCommandHandler(IPropertyOwnershipService ownership, IAgencyRepository agencies, IUnitOfWork uow)
    {
        _ownership = ownership;
        _agencies = agencies;
        _uow = uow;
    }

    public async Task<Unit> Handle(SetPropertyBranchCommand request, CancellationToken ct)
    {
        var property = await _ownership.GetOwnedPropertyOrThrowAsync(
            request.PropertyId, request.RequestingUserId, "change the branch of", ct);

        if (request.BranchId is { } branchId && branchId != Guid.Empty)
        {
            if (property.AgencyId is null)
                throw new ConflictException("هذا الإعلان غير منسوب إلى مكتب، فلا يمكن ربطه بفرع.", ListingOfficeCodes.NoOffice);

            var owner = await _agencies.GetUserAccountAsync(request.RequestingUserId, ct);
            if (owner?.AgencyId != property.AgencyId)
                throw new ForbiddenException(
                    "لم تعد عضوًا في المكتب الذي نُشر الإعلان باسمه.", ListingOfficeCodes.NotOfficeMember);

            await ListingBranchRule.EnsureBranchOfAsync(_agencies, property.AgencyId, branchId, ct);
            property.SetBranch(branchId);
        }
        else
        {
            property.SetBranch(null);
        }

        await _uow.SaveChangesAsync(ct);
        return Unit.Value;
    }
}

/// <summary>
/// Publishes one of the caller's own older listings under the office they belong to now (P4: manual linking, no
/// backfill). Only the listing's owner, only to their own current office, and only a listing not attributed to any
/// office yet: a listing published under an office keeps that history, as at creation.
///
/// A linked listing joins the office's pooled quota, so an active one (not sold, rented or expired) needs a free seat
/// in it, under the same advisory lock and guard as creating a listing. There is no unlink: the attribution is
/// treated exactly like one made at creation.
/// </summary>
public sealed record LinkPropertyToOfficeCommand(Guid PropertyId, Guid RequestingUserId, Guid? BranchId) : IRequest<Unit>;

public sealed class LinkPropertyToOfficeCommandHandler : IRequestHandler<LinkPropertyToOfficeCommand, Unit>
{
    private readonly IPropertyOwnershipService _ownership;
    private readonly IAgencyRepository _agencies;
    private readonly IListingQuotaGuard _quotaGuard;
    private readonly IUnitOfWork _uow;

    public LinkPropertyToOfficeCommandHandler(
        IPropertyOwnershipService ownership,
        IAgencyRepository agencies,
        IListingQuotaGuard quotaGuard,
        IUnitOfWork uow)
    {
        _ownership = ownership;
        _agencies = agencies;
        _quotaGuard = quotaGuard;
        _uow = uow;
    }

    public async Task<Unit> Handle(LinkPropertyToOfficeCommand request, CancellationToken ct)
    {
        var property = await _ownership.GetOwnedPropertyOrThrowAsync(
            request.PropertyId, request.RequestingUserId, "link to an office", ct);

        var owner = await _agencies.GetUserAccountAsync(request.RequestingUserId, ct);
        if (owner?.AgencyId is not { } agencyId)
            throw new ConflictException("أنت لست عضوًا في مكتب عقاري.", ListingOfficeCodes.NotOfficeMember);

        if (property.AgencyId is { } current)
        {
            // Repeating the same request is harmless; moving a listing from another office is not allowed.
            if (current == agencyId) return Unit.Value;
            throw new ConflictException("هذا الإعلان منسوب إلى مكتب آخر.", ListingOfficeCodes.AlreadyLinked);
        }

        var agency = await _agencies.GetByIdAsync(agencyId, ct);
        if (agency is null || agency.IsDeleted || !agency.IsActive)
            throw new ConflictException("مكتبك غير نشط حاليًا.", ListingOfficeCodes.OfficeInactive);

        if (request.BranchId is { } branchId && branchId != Guid.Empty)
            await ListingBranchRule.EnsureBranchOfAsync(_agencies, agencyId, branchId, ct);

        var takesSeat = property.Status is not (PropertyStatus.Sold or PropertyStatus.Rented or PropertyStatus.Expired);
        if (!takesSeat)
        {
            Link(property, agencyId, request.BranchId);
            await _uow.SaveChangesAsync(ct);
            return Unit.Value;
        }

        await _uow.BeginTransactionAsync(ct);
        try
        {
            await _uow.AcquireAdvisoryLockAsync(ListingQuotaLock.ForAgency(agencyId), ct);
            await _quotaGuard.EnsureCapacityAsync(owner, ct);

            Link(property, agencyId, request.BranchId);
            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }

        return Unit.Value;
    }

    private static void Link(Domain.Listings.Entities.Property property, Guid agencyId, Guid? branchId)
    {
        property.SetAgency(agencyId);
        if (branchId is { } id && id != Guid.Empty) property.SetBranch(id);
    }
}
