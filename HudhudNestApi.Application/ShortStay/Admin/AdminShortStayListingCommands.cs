using System.Text.Json;
using FluentValidation;
using MediatR;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Application.ShortStay.Interfaces;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.ShortStay.Entities;

namespace HudhudNestApi.Application.ShortStay.Admin;

// P9-D11: short-stay listings had no administrative take-down. Mirrors the sale/rent one (P8-D10): the
// listing is unpublished with a reason the owner can read, the owner cannot publish it again, existing
// bookings are untouched, and the action is reversible and audited.

public sealed record AdminShortStayListingDto(
    Guid Id,
    string Title,
    string? City,
    Guid OwnerId,
    string AccommodationTypeNameAr,
    bool IsPublished,
    bool IsTakenDown,
    DateTime? TakenDownAt,
    string? TakenDownReason,
    DateTime CreatedAt);

public sealed record AdminShortStayListingFilter(string? Search, bool? TakenDown, int Page, int PageSize);

public sealed record SearchAdminShortStayListingsQuery(AdminShortStayListingFilter Filter)
    : IRequest<PagedResult<AdminShortStayListingDto>>;

public sealed class SearchAdminShortStayListingsQueryHandler
    : IRequestHandler<SearchAdminShortStayListingsQuery, PagedResult<AdminShortStayListingDto>>
{
    private readonly IShortStayListingRepository _listings;

    public SearchAdminShortStayListingsQueryHandler(IShortStayListingRepository listings) => _listings = listings;

    public async Task<PagedResult<AdminShortStayListingDto>> Handle(
        SearchAdminShortStayListingsQuery request, CancellationToken ct)
    {
        var f = request.Filter;
        var page = Math.Max(1, f.Page);
        var pageSize = Math.Clamp(f.PageSize, 1, 100);

        var search = f.Search is null ? null : new string(f.Search.Where(c => !char.IsControl(c)).ToArray());
        var result = await _listings.SearchForAdminAsync(search, f.TakenDown, page, pageSize, ct);

        return new PagedResult<AdminShortStayListingDto>
        {
            Items = result.Items.Select(l => new AdminShortStayListingDto(
                l.Id, l.Title, l.City, l.OwnerId, l.AccommodationType.NameAr, l.IsPublished,
                l.IsTakenDown, l.TakenDownAt, l.TakenDownReason, l.CreatedAt)).ToList(),
            TotalCount = result.TotalCount,
            Page = page,
            PageSize = pageSize
        };
    }
}

public sealed record TakeDownShortStayListingCommand(
    Guid AdminId, Guid ListingId, string? Reason, string? IpAddress, Guid? ReportId = null)
    : IRequest<AdminShortStayListingDto>;

public sealed class TakeDownShortStayListingCommandValidator : AbstractValidator<TakeDownShortStayListingCommand>
{
    public TakeDownShortStayListingCommandValidator()
    {
        RuleFor(x => x.Reason)
            .NotEmpty().WithMessage("A reason is required to take a listing down.")
            .MaximumLength(ShortStayListing.MaxTakeDownReasonLength)
            .Must(r => r is null || !r.Any(char.IsControl)).WithMessage("The reason contains invalid characters.");
    }
}

public sealed record RestoreShortStayListingCommand(
    Guid AdminId, Guid ListingId, string? Reason, string? IpAddress, Guid? ReportId = null)
    : IRequest<AdminShortStayListingDto>;

public sealed class RestoreShortStayListingCommandValidator : AbstractValidator<RestoreShortStayListingCommand>
{
    public RestoreShortStayListingCommandValidator()
    {
        RuleFor(x => x.Reason)
            .MaximumLength(ShortStayListing.MaxTakeDownReasonLength)
            .Must(r => r is null || !r.Any(char.IsControl)).WithMessage("The reason contains invalid characters.");
    }
}

public sealed class AdminShortStayListingCommandHandler
    : IRequestHandler<TakeDownShortStayListingCommand, AdminShortStayListingDto>,
      IRequestHandler<RestoreShortStayListingCommand, AdminShortStayListingDto>
{
    private readonly IShortStayListingRepository _listings;
    private readonly IAuditLogService _audit;
    private readonly IAdministrativeDecisionEngine _decisions;

    public AdminShortStayListingCommandHandler(
        IShortStayListingRepository listings, IAuditLogService audit, IAdministrativeDecisionEngine decisions)
    {
        _listings = listings;
        _audit = audit;
        _decisions = decisions;
    }

    public Task<AdminShortStayListingDto> Handle(TakeDownShortStayListingCommand request, CancellationToken ct) =>
        DecideAsync(AdministrativeAction.HideListing, AuditActions.ShortStayListingTakenDownByAdmin,
            request.AdminId, request.ListingId, request.Reason, request.IpAddress, request.ReportId, ct);

    public Task<AdminShortStayListingDto> Handle(RestoreShortStayListingCommand request, CancellationToken ct) =>
        DecideAsync(AdministrativeAction.RestoreListing, AuditActions.ShortStayListingRestoredByAdmin,
            request.AdminId, request.ListingId, request.Reason, request.IpAddress, request.ReportId, ct);

    // The decision engine changes the listing, stores the decision and tells the owner; this keeps the older endpoint's
    // answer and its own audit row.
    private async Task<AdminShortStayListingDto> DecideAsync(
        AdministrativeAction action, string auditAction, Guid adminId, Guid listingId, string? reason, string? ipAddress,
        Guid? reportId, CancellationToken ct)
    {
        var listing = await _listings.GetByIdWithDetailsAsync(listingId, ct)
            ?? throw new NotFoundException("Listing not found.");

        var before = Snapshot(listing);
        var trimmed = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        await _decisions.ExecuteAsync(
            new ResourceCommand(action, AdministrativeResourceType.ShortStay, listingId, ExpectedVersion: null,
                trimmed is null ? DecisionReasonCodes.NotProvided : DecisionReasonCodes.AdminAction, trimmed, ReportId: reportId),
            new AdminScope.Central(adminId), DecisionContext.CentralCommand, ct);

        await _audit.LogAsync(adminId, auditAction, ipAddress,
            before, JsonSerializer.Serialize(new { snapshot = Snapshot(listing), reason = trimmed }), ct);

        return ToDto(listing);
    }

    private static string Snapshot(ShortStayListing l)
        => JsonSerializer.Serialize(new { listingId = l.Id, ownerId = l.OwnerId, l.IsPublished, l.IsTakenDown });

    private static AdminShortStayListingDto ToDto(ShortStayListing l) => new(
        l.Id, l.Title, l.City, l.OwnerId, l.AccommodationType?.NameAr ?? string.Empty, l.IsPublished,
        l.IsTakenDown, l.TakenDownAt, l.TakenDownReason, l.CreatedAt);
}
