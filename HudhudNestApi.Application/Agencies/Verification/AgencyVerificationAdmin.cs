using HudhudNestApi.Application.Administration;
using HudhudNestApi.Domain.Administration.Enums;
using System.Text.Json;
using FluentValidation;
using MediatR;
using HudhudNestApi.Application.Agencies.Directory;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Audit.Constants;

namespace HudhudNestApi.Application.Agencies.Verification;

/// <summary>Admin list of offices with their verification state (GET /api/admin/agencies).</summary>
public sealed record SearchAgenciesForAdminQuery(AdminAgencyFilter Filter)
    : IRequest<PagedResult<AdminAgencySummaryDto>>;

public sealed class SearchAgenciesForAdminQueryValidator : AbstractValidator<SearchAgenciesForAdminQuery>
{
    public SearchAgenciesForAdminQueryValidator()
    {
        RuleFor(x => x.Filter.Page).GreaterThanOrEqualTo(1).OverridePropertyName("page");
        RuleFor(x => x.Filter.PageSize).InclusiveBetween(1, 100).OverridePropertyName("pageSize");
        RuleFor(x => x.Filter.Search).MaximumLength(100).OverridePropertyName("search");
        RuleFor(x => x.Filter.Status).IsInEnum().When(x => x.Filter.Status.HasValue).OverridePropertyName("status");
    }
}

public sealed class SearchAgenciesForAdminQueryHandler
    : IRequestHandler<SearchAgenciesForAdminQuery, PagedResult<AdminAgencySummaryDto>>
{
    private readonly IAgencyDirectoryReader _reader;

    public SearchAgenciesForAdminQueryHandler(IAgencyDirectoryReader reader) => _reader = reader;

    public Task<PagedResult<AdminAgencySummaryDto>> Handle(SearchAgenciesForAdminQuery request, CancellationToken ct)
        => _reader.SearchForAdminAsync(request.Filter with
        {
            Search = string.IsNullOrWhiteSpace(request.Filter.Search) ? null : request.Filter.Search.Trim(),
        }, ct);
}

/// <summary>An office's verification history, newest first (GET /api/admin/agencies/{id}/verification-history).</summary>
public sealed record GetAgencyVerificationHistoryQuery(Guid AgencyId)
    : IRequest<IReadOnlyList<AgencyVerificationEventDto>>;

public sealed class GetAgencyVerificationHistoryQueryHandler
    : IRequestHandler<GetAgencyVerificationHistoryQuery, IReadOnlyList<AgencyVerificationEventDto>>
{
    private readonly IAgencyDirectoryReader _reader;
    private readonly IAgencyRepository _agencies;

    public GetAgencyVerificationHistoryQueryHandler(IAgencyDirectoryReader reader, IAgencyRepository agencies)
    {
        _reader = reader;
        _agencies = agencies;
    }

    public async Task<IReadOnlyList<AgencyVerificationEventDto>> Handle(
        GetAgencyVerificationHistoryQuery request, CancellationToken ct)
    {
        _ = await _agencies.GetByIdAsync(request.AgencyId, ct)
            ?? throw new NotFoundException("Agency was not found.");
        return await _reader.GetVerificationHistoryAsync(request.AgencyId, ct);
    }
}

/// <summary>
/// Admin sets an office's verification status, with a mandatory reason. The change, its history row and
/// an audit-log entry are written together; the acting admin comes from the token, never the body.
/// </summary>
public sealed record SetAgencyVerificationCommand(
    Guid AgencyId,
    AgencyVerificationStatus Status,
    string Reason,
    Guid AdminUserId,
    string? IpAddress) : IRequest<AdminAgencySummaryDto>;

public sealed class SetAgencyVerificationCommandValidator : AbstractValidator<SetAgencyVerificationCommand>
{
    public SetAgencyVerificationCommandValidator()
    {
        RuleFor(x => x.Status).IsInEnum().WithMessage("حالة التوثيق غير معروفة.");
        RuleFor(x => x.Reason)
            .Must(r => !string.IsNullOrWhiteSpace(r)).WithMessage("سبب تغيير حالة التوثيق مطلوب.")
            .MaximumLength(AgencyVerificationEvent.ReasonMaxLength)
            .WithMessage($"سبب تغيير حالة التوثيق يجب ألا يتجاوز {AgencyVerificationEvent.ReasonMaxLength} حرفًا.");
    }
}

public sealed class SetAgencyVerificationCommandHandler
    : IRequestHandler<SetAgencyVerificationCommand, AdminAgencySummaryDto>
{
    private readonly IAgencyRepository _agencies;
    private readonly IAgencyDirectoryReader _reader;
    private readonly IAdministrativeDecisionEngine _decisions;
    private readonly IUnitOfWork _uow;
    private readonly IAuditLogService _audit;

    public SetAgencyVerificationCommandHandler(
        IAgencyRepository agencies,
        IAgencyDirectoryReader reader,
        IAdministrativeDecisionEngine decisions,
        IUnitOfWork uow,
        IAuditLogService audit)
    {
        _agencies = agencies;
        _reader = reader;
        _decisions = decisions;
        _uow = uow;
        _audit = audit;
    }

    public async Task<AdminAgencySummaryDto> Handle(SetAgencyVerificationCommand request, CancellationToken ct)
    {
        await _decisions.EnsureNoConflictAsync(AdministrativeResourceType.Agency, request.AgencyId, "offices.verify", request.AdminUserId, ct);
        var agency = await _agencies.GetByIdAsync(request.AgencyId, ct)
            ?? throw new NotFoundException("Agency was not found.");

        if (agency.VerificationStatus == request.Status)
            throw new ConflictException("المكتب في هذه الحالة أصلًا.", "AGENCY_VERIFICATION_UNCHANGED");

        var before = agency.VerificationStatus;
        var history = agency.SetVerification(request.Status, request.AdminUserId, request.Reason, DateTime.UtcNow);
        await _agencies.AddVerificationEventAsync(history, ct);
        await _uow.SaveChangesAsync(ct);

        await _audit.LogAsync(
            request.AdminUserId,
            AuditActions.AgencyVerificationChangedByAdmin,
            request.IpAddress,
            JsonSerializer.Serialize(new { agencyId = agency.Id, status = before.ToString() }),
            JsonSerializer.Serialize(new { agencyId = agency.Id, status = request.Status.ToString(), reason = history.Reason }),
            ct);

        return await _reader.GetForAdminAsync(agency.Id, ct)
            ?? throw new NotFoundException("Agency was not found.");
    }
}
