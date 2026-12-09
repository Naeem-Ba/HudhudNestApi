using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Leads;

namespace HudhudNestApi.Application.Leads;

/// <summary>
/// Which office a signed-in member works for, always read from the account on the server and never from a request.
/// Every office-side lead handler goes through this, so an office id supplied by a client can never widen access.
/// </summary>
public sealed class LeadOfficeResolver
{
    private readonly IAgencyRepository _agencies;

    public LeadOfficeResolver(IAgencyRepository agencies) => _agencies = agencies;

    public async Task<Guid> RequireAgencyIdAsync(Guid userId, CancellationToken ct)
    {
        var user = await _agencies.GetUserAccountAsync(userId, ct);
        return user?.AgencyId ?? throw new ForbiddenException("هذه الصفحة مخصصة لأعضاء المكاتب العقارية.");
    }
}

// ── Queries ──────────────────────────────────────────────────────────────

public sealed record GetOfficeLeadsQuery(Guid UserId, OfficeLeadFilter Filter) : IRequest<PagedResult<OfficeLeadListItemDto>>;

public sealed class GetOfficeLeadsQueryHandler : IRequestHandler<GetOfficeLeadsQuery, PagedResult<OfficeLeadListItemDto>>
{
    private readonly LeadOfficeResolver _office;
    private readonly ILeadReader _reader;

    public GetOfficeLeadsQueryHandler(LeadOfficeResolver office, ILeadReader reader) { _office = office; _reader = reader; }

    public async Task<PagedResult<OfficeLeadListItemDto>> Handle(GetOfficeLeadsQuery request, CancellationToken ct)
    {
        var agencyId = await _office.RequireAgencyIdAsync(request.UserId, ct);
        var f = request.Filter;
        return await _reader.ListForOfficeAsync(agencyId, f with
        {
            Page = Math.Max(1, f.Page),
            PageSize = Math.Clamp(f.PageSize, 1, 100),
            Search = string.IsNullOrWhiteSpace(f.Search) ? null : f.Search.Trim()
        }, ct);
    }
}

public sealed record GetOfficeLeadStatsQuery(Guid UserId) : IRequest<OfficeLeadStatsDto>;

public sealed class GetOfficeLeadStatsQueryHandler : IRequestHandler<GetOfficeLeadStatsQuery, OfficeLeadStatsDto>
{
    private readonly LeadOfficeResolver _office;
    private readonly ILeadReader _reader;

    public GetOfficeLeadStatsQueryHandler(LeadOfficeResolver office, ILeadReader reader) { _office = office; _reader = reader; }

    public async Task<OfficeLeadStatsDto> Handle(GetOfficeLeadStatsQuery request, CancellationToken ct)
        => await _reader.OfficeStatsAsync(await _office.RequireAgencyIdAsync(request.UserId, ct), ct);
}

/// <summary>
/// Opens one lead for the office. The first opening marks it as viewed (that is the only side effect of a read here, and
/// it is idempotent). An assignment of another office answers 404, exactly like one that does not exist.
/// </summary>
public sealed record OpenOfficeLeadCommand(Guid UserId, Guid AssignmentId) : IRequest<OfficeLeadDetailDto>;

public sealed class OpenOfficeLeadCommandHandler : IRequestHandler<OpenOfficeLeadCommand, OfficeLeadDetailDto>
{
    private readonly LeadOfficeResolver _office;
    private readonly ILeadRepository _leads;
    private readonly ILeadReader _reader;
    private readonly IUnitOfWork _uow;

    public OpenOfficeLeadCommandHandler(LeadOfficeResolver office, ILeadRepository leads, ILeadReader reader, IUnitOfWork uow)
    { _office = office; _leads = leads; _reader = reader; _uow = uow; }

    public async Task<OfficeLeadDetailDto> Handle(OpenOfficeLeadCommand request, CancellationToken ct)
    {
        var agencyId = await _office.RequireAgencyIdAsync(request.UserId, ct);
        var assignment = await _leads.GetAssignmentOfAgencyForUpdateAsync(request.AssignmentId, agencyId, ct)
            ?? throw new NotFoundException("الطلب غير موجود.");

        var now = DateTime.UtcNow;
        // A request the customer or an administrator closed is read-only: opening it records nothing.
        if (assignment.Status != LeadAssignmentStatus.LeadClosed && assignment.MarkViewed(request.UserId, now))
        {
            await _leads.AddStatusEventAsync(
                LeadStatusEvent.Create(assignment.Id, LeadAssignmentStatus.New, LeadAssignmentStatus.Viewed, LeadContactOutcome.None, request.UserId, now), ct);
            await _uow.SaveChangesAsync(ct);
        }

        return await _reader.OfficeDetailAsync(agencyId, request.AssignmentId, ct)
            ?? throw new NotFoundException("الطلب غير موجود.");
    }
}

// ── Status and notes ─────────────────────────────────────────────────────

public sealed record ChangeLeadStatusRequest(LeadAssignmentStatus Status, LeadContactOutcome? Outcome);

public sealed record ChangeOfficeLeadStatusCommand(Guid UserId, Guid AssignmentId, LeadAssignmentStatus Status, LeadContactOutcome Outcome)
    : IRequest<OfficeLeadDetailDto>;

public sealed class ChangeOfficeLeadStatusCommandValidator : AbstractValidator<ChangeOfficeLeadStatusCommand>
{
    public ChangeOfficeLeadStatusCommandValidator()
    {
        RuleFor(x => x.Status).IsInEnum().NotEqual(LeadAssignmentStatus.New)
            .WithMessage("لا يمكن إرجاع الطلب إلى الحالة «جديد».").WithErrorCode("LEAD_STATUS_INVALID");
        RuleFor(x => x.Outcome).IsInEnum();
    }
}

public sealed class ChangeOfficeLeadStatusCommandHandler : IRequestHandler<ChangeOfficeLeadStatusCommand, OfficeLeadDetailDto>
{
    private readonly LeadOfficeResolver _office;
    private readonly ILeadRepository _leads;
    private readonly ILeadReader _reader;
    private readonly IUnitOfWork _uow;
    private readonly LeadLifecycleService _lifecycle;
    private readonly ILogger<ChangeOfficeLeadStatusCommandHandler> _logger;

    public ChangeOfficeLeadStatusCommandHandler(
        LeadOfficeResolver office, ILeadRepository leads, ILeadReader reader, IUnitOfWork uow, LeadLifecycleService lifecycle,
        ILogger<ChangeOfficeLeadStatusCommandHandler> logger)
    { _office = office; _leads = leads; _reader = reader; _uow = uow; _lifecycle = lifecycle; _logger = logger; }

    public async Task<OfficeLeadDetailDto> Handle(ChangeOfficeLeadStatusCommand request, CancellationToken ct)
    {
        var agencyId = await _office.RequireAgencyIdAsync(request.UserId, ct);
        var assignment = await _leads.GetAssignmentOfAgencyForUpdateAsync(request.AssignmentId, agencyId, ct)
            ?? throw new NotFoundException("الطلب غير موجود.");

        if (assignment.Status == LeadAssignmentStatus.LeadClosed)
            throw new ConflictException("أُغلق الطلب ولا يمكن تغيير حالته.", "LEAD_CLOSED");

        var now = DateTime.UtcNow;
        var previous = assignment.ChangeStatus(request.Status, request.Outcome, request.UserId, now);
        if (previous != request.Status || request.Outcome != LeadContactOutcome.None)
        {
            await _leads.AddStatusEventAsync(
                LeadStatusEvent.Create(assignment.Id, previous, request.Status, request.Outcome, request.UserId, now), ct);
            await _uow.SaveChangesAsync(ct);
            // "Completed" never closes the request: it starts the grace period and asks the customer. The status change above is
            // already saved, so a failure here must not hide it from the office; the escalation job starts a missing grace later.
            try { await _lifecycle.OnOfficeStatusChangedAsync(assignment.Id, agencyId, assignment.LeadId, previous, request.Status, request.UserId, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Starting the completion grace failed; the lifecycle sweep will repair it. AssignmentId={AssignmentId}", assignment.Id);
            }
        }

        return await _reader.OfficeDetailAsync(agencyId, request.AssignmentId, ct)
            ?? throw new NotFoundException("الطلب غير موجود.");
    }
}

public sealed record AddLeadNoteRequest(string? Text, LeadContactOutcome? Outcome);

/// <summary>
/// Adds an internal note, optionally with the outcome of a contact attempt. A note with an outcome also moves a lead that
/// nobody had contacted yet to Contacted, so "log the contact result" is one step.
/// </summary>
public sealed record AddOfficeLeadNoteCommand(Guid UserId, Guid AssignmentId, string? Text, LeadContactOutcome Outcome)
    : IRequest<OfficeLeadDetailDto>;

public sealed class AddOfficeLeadNoteCommandValidator : AbstractValidator<AddOfficeLeadNoteCommand>
{
    public AddOfficeLeadNoteCommandValidator()
    {
        RuleFor(x => x.Text).Must(t => !string.IsNullOrWhiteSpace(t)).WithMessage("نص الملاحظة مطلوب.").WithErrorCode("NOTE_REQUIRED")
            .Must(t => t is null || t.Trim().Length <= LeadAssignmentNote.TextMaxLength).WithMessage("الملاحظة طويلة جدًا.").WithErrorCode("NOTE_TOO_LONG");
        RuleFor(x => x.Outcome).IsInEnum();
    }
}

public sealed class AddOfficeLeadNoteCommandHandler : IRequestHandler<AddOfficeLeadNoteCommand, OfficeLeadDetailDto>
{
    private readonly LeadOfficeResolver _office;
    private readonly ILeadRepository _leads;
    private readonly ILeadReader _reader;
    private readonly IUnitOfWork _uow;

    public AddOfficeLeadNoteCommandHandler(LeadOfficeResolver office, ILeadRepository leads, ILeadReader reader, IUnitOfWork uow)
    { _office = office; _leads = leads; _reader = reader; _uow = uow; }

    public async Task<OfficeLeadDetailDto> Handle(AddOfficeLeadNoteCommand request, CancellationToken ct)
    {
        var agencyId = await _office.RequireAgencyIdAsync(request.UserId, ct);
        var assignment = await _leads.GetAssignmentOfAgencyForUpdateAsync(request.AssignmentId, agencyId, ct)
            ?? throw new NotFoundException("الطلب غير موجود.");

        if (assignment.Status == LeadAssignmentStatus.LeadClosed)
            throw new ConflictException("أُغلق الطلب ولا يمكن إضافة ملاحظات عليه.", "LEAD_CLOSED");

        var now = DateTime.UtcNow;
        await _leads.AddNoteAsync(LeadAssignmentNote.Create(assignment.Id, request.UserId, request.Text!, request.Outcome, now), ct);

        if (request.Outcome != LeadContactOutcome.None)
        {
            var target = assignment.Status is LeadAssignmentStatus.New or LeadAssignmentStatus.Viewed
                ? LeadAssignmentStatus.Contacted
                : assignment.Status;
            var previous = assignment.ChangeStatus(target, request.Outcome, request.UserId, now);
            await _leads.AddStatusEventAsync(LeadStatusEvent.Create(assignment.Id, previous, target, request.Outcome, request.UserId, now), ct);
        }

        await _uow.SaveChangesAsync(ct);
        return await _reader.OfficeDetailAsync(agencyId, request.AssignmentId, ct)
            ?? throw new NotFoundException("الطلب غير موجود.");
    }
}

// ── Office settings: accepted kinds and extra coverage areas ─────────────

/// <summary>Builds the settings answer for one office; shared by the read and the update so both always say the same thing.</summary>
internal static class OfficeLeadSettingsFactory
{
    public static async Task<OfficeLeadSettingsDto> BuildAsync(Agency agency, ILeadRepository leads, int cap, CancellationToken ct)
    {
        var areas = await leads.GetCoverageAreasAsync(agency.Id, ct);
        var recipients = await leads.GetNotificationRecipientsAsync(agency.Id, agency.OwnerUserId, agency.LeadNotifyMode, Math.Max(1, cap), ct);
        return new OfficeLeadSettingsDto(
            agency.AcceptsBuyLeads, agency.AcceptsRentLeads, agency.LeadsBlocked,
            areas.Select(a => new CoverageAreaDto(a.Id, a.GovernorateId, a.DistrictId)).ToList(),
            agency.LeadNotifyMode, recipients.EligibleTotal, recipients.EligibleTotal > Math.Max(1, cap));
    }
}

public sealed record GetOfficeLeadSettingsQuery(Guid UserId) : IRequest<OfficeLeadSettingsDto>;

public sealed class GetOfficeLeadSettingsQueryHandler : IRequestHandler<GetOfficeLeadSettingsQuery, OfficeLeadSettingsDto>
{
    private readonly LeadOfficeResolver _office;
    private readonly IAgencyRepository _agencies;
    private readonly ILeadRepository _leads;
    private readonly IOptions<LeadOptions> _options;

    public GetOfficeLeadSettingsQueryHandler(LeadOfficeResolver office, IAgencyRepository agencies, ILeadRepository leads, IOptions<LeadOptions> options)
    { _office = office; _agencies = agencies; _leads = leads; _options = options; }

    public async Task<OfficeLeadSettingsDto> Handle(GetOfficeLeadSettingsQuery request, CancellationToken ct)
    {
        var agencyId = await _office.RequireAgencyIdAsync(request.UserId, ct);
        var agency = await _agencies.GetByIdAsync(agencyId, ct) ?? throw new NotFoundException("المكتب غير موجود.");
        return await OfficeLeadSettingsFactory.BuildAsync(agency, _leads, _options.Value.MaxNotifyRecipientsPerOffice, ct);
    }
}

/// <param name="NotifyMode">Who in the office is told about a new lead; null leaves it unchanged (older clients do not send it).</param>
public sealed record UpdateOfficeLeadPreferencesCommand(Guid UserId, bool AcceptsBuy, bool AcceptsRent, LeadNotifyMode? NotifyMode = null)
    : IRequest<OfficeLeadSettingsDto>;

public sealed class UpdateOfficeLeadPreferencesCommandHandler : IRequestHandler<UpdateOfficeLeadPreferencesCommand, OfficeLeadSettingsDto>
{
    private readonly LeadOfficeResolver _office;
    private readonly IAgencyRepository _agencies;
    private readonly ILeadRepository _leads;
    private readonly IUnitOfWork _uow;
    private readonly IOptions<LeadOptions> _options;

    public UpdateOfficeLeadPreferencesCommandHandler(
        LeadOfficeResolver office, IAgencyRepository agencies, ILeadRepository leads, IUnitOfWork uow, IOptions<LeadOptions> options)
    { _office = office; _agencies = agencies; _leads = leads; _uow = uow; _options = options; }

    public async Task<OfficeLeadSettingsDto> Handle(UpdateOfficeLeadPreferencesCommand request, CancellationToken ct)
    {
        var agencyId = await _office.RequireAgencyIdAsync(request.UserId, ct);
        var agency = await _agencies.GetByIdAsync(agencyId, ct) ?? throw new NotFoundException("المكتب غير موجود.");
        if (agency.OwnerUserId != request.UserId)
            throw new ForbiddenException("تعديل إعدادات الطلبات لمالك المكتب فقط.");

        var now = DateTime.UtcNow;
        agency.SetLeadPreferences(request.AcceptsBuy, request.AcceptsRent, now);
        if (request.NotifyMode is { } mode) agency.SetLeadNotifyMode(mode, now);
        await _uow.SaveChangesAsync(ct);

        return await OfficeLeadSettingsFactory.BuildAsync(agency, _leads, _options.Value.MaxNotifyRecipientsPerOffice, ct);
    }
}

public sealed record AddCoverageAreaRequest(int GovernorateId, int? DistrictId);

public sealed record AddOfficeCoverageAreaCommand(Guid UserId, int GovernorateId, int? DistrictId) : IRequest<CoverageAreaDto>;

public sealed class AddOfficeCoverageAreaCommandHandler : IRequestHandler<AddOfficeCoverageAreaCommand, CoverageAreaDto>
{
    private readonly LeadOfficeResolver _office;
    private readonly IAgencyRepository _agencies;
    private readonly ILeadRepository _leads;
    private readonly IUnitOfWork _uow;

    public AddOfficeCoverageAreaCommandHandler(LeadOfficeResolver office, IAgencyRepository agencies, ILeadRepository leads, IUnitOfWork uow)
    { _office = office; _agencies = agencies; _leads = leads; _uow = uow; }

    public async Task<CoverageAreaDto> Handle(AddOfficeCoverageAreaCommand request, CancellationToken ct)
    {
        var agencyId = await _office.RequireAgencyIdAsync(request.UserId, ct);
        var agency = await _agencies.GetByIdAsync(agencyId, ct) ?? throw new NotFoundException("المكتب غير موجود.");
        if (agency.OwnerUserId != request.UserId)
            throw new ForbiddenException("تعديل مناطق التغطية لمالك المكتب فقط.");

        if (!await _leads.IsPlaceChainValidAsync(request.GovernorateId, request.DistrictId, null, ct))
            throw new Common.Exceptions.ValidationException("governorateId", "المحافظة أو المنطقة غير صالحة.", "PLACE_INVALID");

        var current = await _leads.GetCoverageAreasAsync(agencyId, ct);
        if (current.Any(a => a.GovernorateId == request.GovernorateId && a.DistrictId == request.DistrictId))
            throw new ConflictException("هذه المنطقة مضافة أصلًا.", "COVERAGE_DUPLICATE");
        if (current.Count >= AgencyCoverageArea.MaxPerAgency)
            throw new ConflictException("بلغتم الحد الأقصى من مناطق التغطية.", "COVERAGE_LIMIT");

        var area = AgencyCoverageArea.Create(agencyId, request.GovernorateId, request.DistrictId, DateTime.UtcNow);
        await _leads.AddCoverageAreaAsync(area, ct);
        await _uow.SaveChangesAsync(ct);
        return new CoverageAreaDto(area.Id, area.GovernorateId, area.DistrictId);
    }
}

public sealed record RemoveOfficeCoverageAreaCommand(Guid UserId, Guid AreaId) : IRequest;

public sealed class RemoveOfficeCoverageAreaCommandHandler : IRequestHandler<RemoveOfficeCoverageAreaCommand>
{
    private readonly LeadOfficeResolver _office;
    private readonly IAgencyRepository _agencies;
    private readonly ILeadRepository _leads;
    private readonly IUnitOfWork _uow;

    public RemoveOfficeCoverageAreaCommandHandler(LeadOfficeResolver office, IAgencyRepository agencies, ILeadRepository leads, IUnitOfWork uow)
    { _office = office; _agencies = agencies; _leads = leads; _uow = uow; }

    public async Task Handle(RemoveOfficeCoverageAreaCommand request, CancellationToken ct)
    {
        var agencyId = await _office.RequireAgencyIdAsync(request.UserId, ct);
        var agency = await _agencies.GetByIdAsync(agencyId, ct) ?? throw new NotFoundException("المكتب غير موجود.");
        if (agency.OwnerUserId != request.UserId)
            throw new ForbiddenException("تعديل مناطق التغطية لمالك المكتب فقط.");

        var area = await _leads.GetCoverageAreaAsync(agencyId, request.AreaId, ct)
            ?? throw new NotFoundException("المنطقة غير موجودة.");
        _leads.RemoveCoverageArea(area);
        await _uow.SaveChangesAsync(ct);
    }
}
