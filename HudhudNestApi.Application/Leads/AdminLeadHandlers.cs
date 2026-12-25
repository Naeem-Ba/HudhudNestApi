using System.Text.Json;
using FluentValidation;
using MediatR;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Leads;

namespace HudhudNestApi.Application.Leads;

// Every admin lead request is authorised on the controller class (Role Admin); the acting admin comes from the token.

public sealed record GetAdminLeadsQuery(AdminLeadFilter Filter) : IRequest<PagedResult<AdminLeadListItemDto>>;

public sealed class GetAdminLeadsQueryHandler : IRequestHandler<GetAdminLeadsQuery, PagedResult<AdminLeadListItemDto>>
{
    private readonly ILeadReader _reader;
    public GetAdminLeadsQueryHandler(ILeadReader reader) => _reader = reader;

    public Task<PagedResult<AdminLeadListItemDto>> Handle(GetAdminLeadsQuery request, CancellationToken ct)
    {
        var f = request.Filter;
        return _reader.ListForAdminAsync(f with
        {
            Page = Math.Max(1, f.Page),
            PageSize = Math.Clamp(f.PageSize, 1, 100),
            Reference = string.IsNullOrWhiteSpace(f.Reference) ? null : f.Reference.Trim().ToUpperInvariant()
        }, DateTime.UtcNow, ct);
    }
}

public sealed record GetAdminLeadQuery(Guid LeadId) : IRequest<AdminLeadDetailDto>;

public sealed class GetAdminLeadQueryHandler : IRequestHandler<GetAdminLeadQuery, AdminLeadDetailDto>
{
    private readonly ILeadReader _reader;
    public GetAdminLeadQueryHandler(ILeadReader reader) => _reader = reader;

    public async Task<AdminLeadDetailDto> Handle(GetAdminLeadQuery request, CancellationToken ct)
        => await _reader.AdminDetailAsync(request.LeadId, ct) ?? throw new NotFoundException("الطلب غير موجود.");
}

public sealed record GetAdminLeadStatsQuery(int Days) : IRequest<AdminLeadStatsDto>;

public sealed class GetAdminLeadStatsQueryHandler : IRequestHandler<GetAdminLeadStatsQuery, AdminLeadStatsDto>
{
    private readonly ILeadReader _reader;
    public GetAdminLeadStatsQueryHandler(ILeadReader reader) => _reader = reader;

    public Task<AdminLeadStatsDto> Handle(GetAdminLeadStatsQuery request, CancellationToken ct)
        => _reader.AdminStatsAsync(Math.Clamp(request.Days, 1, 365), DateTime.UtcNow, ct);
}

public sealed record GetAdminLeadOfficesQuery(string? Search, bool BlockedOnly, int Page, int PageSize) : IRequest<PagedResult<AdminOfficeLeadPerformanceDto>>;

public sealed class GetAdminLeadOfficesQueryHandler : IRequestHandler<GetAdminLeadOfficesQuery, PagedResult<AdminOfficeLeadPerformanceDto>>
{
    private readonly ILeadReader _reader;
    public GetAdminLeadOfficesQueryHandler(ILeadReader reader) => _reader = reader;

    public Task<PagedResult<AdminOfficeLeadPerformanceDto>> Handle(GetAdminLeadOfficesQuery request, CancellationToken ct)
        => _reader.AdminOfficesAsync(
            string.IsNullOrWhiteSpace(request.Search) ? null : request.Search.Trim(), request.BlockedOnly,
            Math.Max(1, request.Page), Math.Clamp(request.PageSize, 1, 100), ct);
}

/// <summary>
/// Sends an existing lead to more offices. With explicit offices they are added as Manual; otherwise the normal rule picks
/// the next best offices, never one that already has the lead. The lead stays one record; only assignments are added.
/// </summary>
public sealed record RedistributeLeadCommand(Guid LeadId, IReadOnlyList<Guid>? AgencyIds, int? ExtraCount, Guid AdminUserId, string? IpAddress)
    : IRequest<RedistributeLeadResultDto>;

public sealed class RedistributeLeadCommandHandler : IRequestHandler<RedistributeLeadCommand, RedistributeLeadResultDto>
{
    private readonly ILeadRepository _leads;
    private readonly IAgencyRepository _agencies;
    private readonly ILeadOfficeMatcher _matcher;
    private readonly LeadDistributionService _distribution;
    private readonly LeadNotificationDispatcher _notifier;
    private readonly IUnitOfWork _uow;
    private readonly IAuditLogService _audit;
    private readonly IAgencyStandingPolicy _standing;

    public RedistributeLeadCommandHandler(
        ILeadRepository leads, IAgencyRepository agencies, ILeadOfficeMatcher matcher, LeadDistributionService distribution,
        LeadNotificationDispatcher notifier, IUnitOfWork uow, IAuditLogService audit, IAgencyStandingPolicy standing)
    {
        _standing = standing;
        _leads = leads; _agencies = agencies; _matcher = matcher; _distribution = distribution; _notifier = notifier; _uow = uow; _audit = audit;
    }

    public async Task<RedistributeLeadResultDto> Handle(RedistributeLeadCommand request, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        PublicLead lead;
        int added;

        await _uow.BeginTransactionAsync(ct);
        try
        {
            lead = await _leads.GetLeadForUpdateAsync(request.LeadId, ct) ?? throw new NotFoundException("الطلب غير موجود.");
            // After the retention job removed the visitor's data there is nobody left to contact: sending it to an office would
            // only hand out an empty request.
            if (lead.PersonalDataErasedAt is not null)
                throw new ConflictException("بيانات صاحب الطلب أُزيلت وفق سياسة الاحتفاظ، فلا يمكن إعادة توزيعه.", "LEAD_DATA_ERASED");
            if (lead.IsClosed)
                throw new ConflictException("الطلب مغلق. أعد فتحه أولًا إن أردت إرساله إلى مكاتب أخرى.", "LEAD_CLOSED");
            // One redistribution per lead at a time, so two admins cannot add the same office twice.
            await _uow.AcquireAdvisoryLockAsync(LeadEscalationService.LeadLockKey(lead.Id), ct);

            var assigned = (await _leads.GetAssignedAgencyIdsAsync(lead.Id, ct)).ToHashSet();

            if (request.AgencyIds is { Count: > 0 })
            {
                added = 0;
                var rank = assigned.Count + 1;
                var round = lead.DistributionRounds + 1;
                foreach (var agencyId in request.AgencyIds.Distinct())
                {
                    if (assigned.Contains(agencyId)) continue;
                    var agency = await _agencies.GetByIdAsync(agencyId, ct) ?? throw new NotFoundException("مكتب غير موجود.");
                    if (!agency.IsActive || agency.LeadsBlocked || !await _standing.IsPubliclyVisibleAsync(agency.Id, ct))
                        throw new ConflictException("لا يمكن إرسال الطلب إلى مكتب غير نشط أو موقوف الاستقبال.", "OFFICE_NOT_ELIGIBLE");
                    await _leads.AddAssignmentAsync(LeadAssignment.Create(lead.Id, agencyId, LeadMatchLevel.Manual, rank++, round, request.AdminUserId, now), ct);
                    added++;
                }
                lead.MarkDistributed(added, now);
            }
            else
            {
                added = await _distribution.DistributeAsync(lead, assigned, Math.Clamp(request.ExtraCount ?? 3, 1, 20), request.AdminUserId, now, ct);
            }

            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }

        await _audit.LogAsync(request.AdminUserId, AuditActions.LeadRedistributedByAdmin, request.IpAddress, null,
            JsonSerializer.Serialize(new { leadId = lead.Id, added, manual = request.AgencyIds is { Count: > 0 } }), ct);
        await _notifier.DispatchForLeadAsync(lead.Id, ct);
        return new RedistributeLeadResultDto(lead.Id, added, lead.Status);
    }
}

// ── Close / reopen by an administrator ───────────────────────────────────

/// <summary>Both actions need a written reason of 10 to 500 characters; it is stored in the append-only history of the request.</summary>
internal static class AdminLeadReasonRules
{
    public const int MinLength = 10;

    public static IRuleBuilderOptions<T, string?> Reason<T>(this IRuleBuilder<T, string?> rule)
        => rule.Must(r => !string.IsNullOrWhiteSpace(r) && r.Trim().Length >= MinLength)
                .WithMessage("سبب الإجراء مطلوب (10 أحرف على الأقل).").WithErrorCode("LEAD_REASON_REQUIRED")
            .Must(r => r is null || r.Trim().Length <= LeadLifecycleEvent.ReasonMaxLength)
                .WithMessage("سبب الإجراء طويل جدًا.").WithErrorCode("LEAD_REASON_TOO_LONG");
}

public sealed record CloseLeadByAdminCommand(Guid LeadId, string? Reason, Guid AdminUserId, string? IpAddress) : IRequest<AdminLeadStateResultDto>;

public sealed class CloseLeadByAdminCommandValidator : AbstractValidator<CloseLeadByAdminCommand>
{
    public CloseLeadByAdminCommandValidator() => RuleFor(x => x.Reason).Reason();
}

public sealed class CloseLeadByAdminCommandHandler : IRequestHandler<CloseLeadByAdminCommand, AdminLeadStateResultDto>
{
    private readonly LeadLifecycleService _lifecycle;
    public CloseLeadByAdminCommandHandler(LeadLifecycleService lifecycle) => _lifecycle = lifecycle;

    public async Task<AdminLeadStateResultDto> Handle(CloseLeadByAdminCommand request, CancellationToken ct)
        => new(request.LeadId, await _lifecycle.AdminCloseAsync(request.LeadId, request.AdminUserId, request.Reason!.Trim(), request.IpAddress, ct));
}

public sealed record ReopenLeadByAdminCommand(Guid LeadId, string? Reason, Guid AdminUserId, string? IpAddress) : IRequest<AdminLeadStateResultDto>;

public sealed class ReopenLeadByAdminCommandValidator : AbstractValidator<ReopenLeadByAdminCommand>
{
    public ReopenLeadByAdminCommandValidator() => RuleFor(x => x.Reason).Reason();
}

public sealed class ReopenLeadByAdminCommandHandler : IRequestHandler<ReopenLeadByAdminCommand, AdminLeadStateResultDto>
{
    private readonly LeadLifecycleService _lifecycle;
    public ReopenLeadByAdminCommandHandler(LeadLifecycleService lifecycle) => _lifecycle = lifecycle;

    public async Task<AdminLeadStateResultDto> Handle(ReopenLeadByAdminCommand request, CancellationToken ct)
        => new(request.LeadId, await _lifecycle.AdminReopenAsync(request.LeadId, request.AdminUserId, request.Reason!.Trim(), request.IpAddress, ct));
}

/// <summary>
/// Withdraws the optional marketing consent of one request (a visitor asked the privacy contact to). The request itself and
/// its assignments are not touched. The audit entry holds the lead id only, never contact data.
/// </summary>
public sealed record WithdrawLeadMarketingConsentCommand(Guid LeadId, Guid AdminUserId, string? IpAddress) : IRequest<bool>;

public sealed class WithdrawLeadMarketingConsentCommandHandler : IRequestHandler<WithdrawLeadMarketingConsentCommand, bool>
{
    private readonly ILeadRepository _leads;
    private readonly IUnitOfWork _uow;
    private readonly IAuditLogService _audit;

    public WithdrawLeadMarketingConsentCommandHandler(ILeadRepository leads, IUnitOfWork uow, IAuditLogService audit)
    {
        _leads = leads; _uow = uow; _audit = audit;
    }

    public async Task<bool> Handle(WithdrawLeadMarketingConsentCommand request, CancellationToken ct)
    {
        var lead = await _leads.GetLeadForUpdateAsync(request.LeadId, ct) ?? throw new NotFoundException("الطلب غير موجود.");
        var changed = lead.WithdrawMarketingConsent(DateTime.UtcNow);
        if (changed)
        {
            await _uow.SaveChangesAsync(ct);
            await _audit.LogAsync(request.AdminUserId, AuditActions.LeadMarketingConsentWithdrawn, request.IpAddress, null,
                JsonSerializer.Serialize(new { leadId = lead.Id }), ct);
        }
        return changed;
    }
}

public sealed record BlockOfficeLeadsCommand(Guid AgencyId, string? Reason, Guid AdminUserId, string? IpAddress) : IRequest;

public sealed class BlockOfficeLeadsCommandValidator : AbstractValidator<BlockOfficeLeadsCommand>
{
    public BlockOfficeLeadsCommandValidator()
    {
        RuleFor(x => x.Reason).Must(r => !string.IsNullOrWhiteSpace(r)).WithMessage("سبب إيقاف الاستقبال مطلوب.").WithErrorCode("REASON_REQUIRED")
            .Must(r => r is null || r.Trim().Length <= 500).WithMessage("السبب طويل جدًا.").WithErrorCode("REASON_TOO_LONG");
    }
}

public sealed class BlockOfficeLeadsCommandHandler : IRequestHandler<BlockOfficeLeadsCommand>
{
    private readonly IAgencyRepository _agencies;
    private readonly IUnitOfWork _uow;
    private readonly IAuditLogService _audit;

    public BlockOfficeLeadsCommandHandler(IAgencyRepository agencies, IUnitOfWork uow, IAuditLogService audit)
    { _agencies = agencies; _uow = uow; _audit = audit; }

    public async Task Handle(BlockOfficeLeadsCommand request, CancellationToken ct)
    {
        var agency = await _agencies.GetByIdAsync(request.AgencyId, ct) ?? throw new NotFoundException("المكتب غير موجود.");
        agency.BlockLeads(request.Reason!, request.AdminUserId, DateTime.UtcNow);
        await _uow.SaveChangesAsync(ct);
        await _audit.LogAsync(request.AdminUserId, AuditActions.LeadOfficeBlockedByAdmin, request.IpAddress, null,
            JsonSerializer.Serialize(new { agencyId = agency.Id }), ct);
    }
}

public sealed record UnblockOfficeLeadsCommand(Guid AgencyId, Guid AdminUserId, string? IpAddress) : IRequest;

public sealed class UnblockOfficeLeadsCommandHandler : IRequestHandler<UnblockOfficeLeadsCommand>
{
    private readonly IAgencyRepository _agencies;
    private readonly IUnitOfWork _uow;
    private readonly IAuditLogService _audit;

    public UnblockOfficeLeadsCommandHandler(IAgencyRepository agencies, IUnitOfWork uow, IAuditLogService audit)
    { _agencies = agencies; _uow = uow; _audit = audit; }

    public async Task Handle(UnblockOfficeLeadsCommand request, CancellationToken ct)
    {
        var agency = await _agencies.GetByIdAsync(request.AgencyId, ct) ?? throw new NotFoundException("المكتب غير موجود.");
        agency.UnblockLeads(DateTime.UtcNow);
        await _uow.SaveChangesAsync(ct);
        await _audit.LogAsync(request.AdminUserId, AuditActions.LeadOfficeUnblockedByAdmin, request.IpAddress, null,
            JsonSerializer.Serialize(new { agencyId = agency.Id }), ct);
    }
}


public sealed record GetLeadChannelStatusQuery : IRequest<LeadChannelStatusDto>;

/// <summary>
/// Read-only check of the notice channels for the administrator. Warnings are codes the page translates; nothing secret is read out.
/// </summary>
public sealed class GetLeadChannelStatusQueryHandler : IRequestHandler<GetLeadChannelStatusQuery, LeadChannelStatusDto>
{
    private readonly ILeadReader _reader;
    private readonly ILeadChannelProbe _probe;
    private readonly Microsoft.Extensions.Options.IOptions<LeadOptions> _options;
    private readonly TimeProvider _clock;

    public GetLeadChannelStatusQueryHandler(
        ILeadReader reader, ILeadChannelProbe probe, Microsoft.Extensions.Options.IOptions<LeadOptions> options, TimeProvider clock)
    {
        _reader = reader;
        _probe = probe;
        _options = options;
        _clock = clock;
    }

    public async Task<LeadChannelStatusDto> Handle(GetLeadChannelStatusQuery request, CancellationToken ct)
    {
        var o = _options.Value;
        var now = _clock.GetUtcNow().UtcDateTime;
        var config = _probe.Describe();
        var counts = await _reader.AdminChannelCountsAsync(LeadNotificationDispatcher.MaxAttempts, now, ct);
        var trackingKey = o.TrackingKeys.TryGetValue(o.ActiveTrackingKeyVersion, out var key) && !string.IsNullOrWhiteSpace(key);

        var warnings = new List<string>();
        if (!config.PushConfigured) warnings.Add("PUSH_NOT_CONFIGURED");
        if (!config.CustomerEmailEnabled) warnings.Add("CUSTOMER_EMAIL_DISABLED");
        if (!config.FrontendUrlIsHttps) warnings.Add("FRONTEND_URL_NOT_HTTPS");
        if (!trackingKey) warnings.Add("TRACKING_KEY_MISSING");
        if (counts.StuckAssignments > 0) warnings.Add("NOTICES_STUCK");
        if (counts.OfficesTotal > 0 && counts.OfficesWithPushDevice == 0) warnings.Add("NO_OFFICE_HAS_DEVICE");
        if (counts.CustomerNoticesFailed30Days > 0) warnings.Add("CUSTOMER_NOTICES_FAILED");

        return new LeadChannelStatusDto(
            config.PushConfigured, config.EmailProvider, config.CustomerEmailEnabled, config.FrontendUrlIsHttps, trackingKey,
            o.EscalationJobEnabled, counts.OfficesTotal, counts.OfficesOwnerOnly, counts.OfficesAllMembers, counts.OfficesWithPushDevice,
            counts.RegisteredDevices, counts.UnnotifiedAssignments, counts.StuckAssignments,
            counts.OldestUnnotifiedAt is { } at ? (int)Math.Max(0, (now - at).TotalMinutes) : null,
            counts.CustomerNoticesFailed30Days, LeadNotificationDispatcher.MaxAttempts, warnings, now);
    }
}


public sealed record GetAdminLeadMetricsQuery(int Days) : IRequest<AdminLeadMetricsDto>;

public sealed class GetAdminLeadMetricsQueryHandler : IRequestHandler<GetAdminLeadMetricsQuery, AdminLeadMetricsDto>
{
    private readonly ILeadReader _reader;
    private readonly TimeProvider _clock;

    public GetAdminLeadMetricsQueryHandler(ILeadReader reader, TimeProvider clock)
    {
        _reader = reader;
        _clock = clock;
    }

    public Task<AdminLeadMetricsDto> Handle(GetAdminLeadMetricsQuery request, CancellationToken ct)
        => _reader.AdminMetricsAsync(Math.Clamp(request.Days, 1, 365), _clock.GetUtcNow().UtcDateTime, ct);
}
