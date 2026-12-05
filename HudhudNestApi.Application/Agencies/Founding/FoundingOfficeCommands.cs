using System.Text.Json;
using FluentValidation;
using MediatR;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Agencies.Founding;
using HudhudNestApi.Domain.Audit.Constants;

namespace HudhudNestApi.Application.Agencies.Founding;

/// <summary>Serialises badge changes for one office, so two requests for the same office never interleave.</summary>
internal static class FoundingOfficeLocks
{
    public static long ForAgency(Guid agencyId) => BitConverter.ToInt64(agencyId.ToByteArray(), 0) ^ 0x464F_554E_4442_4447;
}

/// <summary>
/// Grants the badge. Admin only (the controller class is Admin-authorised; the acting admin comes from the token).
/// Idempotent: granting an office that already holds it writes nothing and says so. Refused for an office that is
/// inactive or not verified. The advisory regional target is never consulted to refuse.
/// </summary>
public sealed record GrantFoundingOfficeCommand(Guid AgencyId, Guid AdminUserId, string? IpAddress)
    : IRequest<FoundingOfficeChangeResultDto>;

public sealed class GrantFoundingOfficeCommandValidator : AbstractValidator<GrantFoundingOfficeCommand>
{
    public GrantFoundingOfficeCommandValidator()
    {
        RuleFor(x => x.AgencyId).NotEmpty().WithMessage("معرّف المكتب مطلوب.");
        RuleFor(x => x.AdminUserId).NotEmpty().WithMessage("معرّف المسؤول مطلوب.");
    }
}

public sealed class GrantFoundingOfficeCommandHandler : IRequestHandler<GrantFoundingOfficeCommand, FoundingOfficeChangeResultDto>
{
    private readonly IAgencyRepository _agencies;
    private readonly IFoundingOfficeRepository _founding;
    private readonly IUnitOfWork _uow;
    private readonly IAuditLogService _audit;
    private readonly FoundingOfficeNotifier _notifier;

    public GrantFoundingOfficeCommandHandler(
        IAgencyRepository agencies, IFoundingOfficeRepository founding, IUnitOfWork uow,
        IAuditLogService audit, FoundingOfficeNotifier notifier)
    {
        _agencies = agencies;
        _founding = founding;
        _uow = uow;
        _audit = audit;
        _notifier = notifier;
    }

    public async Task<FoundingOfficeChangeResultDto> Handle(GrantFoundingOfficeCommand request, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        Agency agency;
        FoundingOfficeBadge badge;
        FoundingOfficeEvent history;

        await _uow.BeginTransactionAsync(ct);
        try
        {
            await _uow.AcquireAdvisoryLockAsync(FoundingOfficeLocks.ForAgency(request.AgencyId), ct);

            agency = await _agencies.GetByIdAsync(request.AgencyId, ct)
                ?? throw new NotFoundException("Agency was not found.");

            var existing = await _founding.GetBadgeForUpdateAsync(agency.Id, ct);
            if (existing is { IsActive: true })
            {
                await _uow.CommitTransactionAsync(ct);
                return new FoundingOfficeChangeResultDto(agency.Id, FoundingOfficeBadgeStatus.Active, existing.GrantedAt, true,
                    agency.GovernorateId, false);
            }

            var blockers = FoundingOfficeEligibility.Blockers(agency);
            if (blockers.Count > 0)
                throw new ConflictException(
                    blockers[0] == FoundingOfficeEligibility.NotVerified
                        ? "لا يمكن منح الشارة لمكتب غير موثّق."
                        : "لا يمكن منح الشارة لمكتب غير نشط.",
                    blockers[0]);

            if (existing is null)
            {
                (badge, history) = FoundingOfficeBadge.Grant(agency, request.AdminUserId, now);
                await _founding.AddBadgeAsync(badge, ct);
            }
            else
            {
                badge = existing;
                history = badge.Regrant(agency, request.AdminUserId, now);
            }

            await _founding.AddEventAsync(history, ct);
            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }

        await _audit.LogAsync(
            request.AdminUserId,
            AuditActions.FoundingOfficeGrantedByAdmin,
            request.IpAddress,
            null,
            JsonSerializer.Serialize(new { agencyId = agency.Id, governorateId = agency.GovernorateId, grantCount = badge.GrantCount }),
            ct);
        await _notifier.GrantedAsync(agency, history.Id, ct);

        var exceeds = false;
        if (agency.GovernorateId is { } gid && await _founding.GetTargetCountAsync(gid, ct) is { } target)
            exceeds = await _founding.CountActiveInGovernorateAsync(gid, ct) > target;

        return new FoundingOfficeChangeResultDto(agency.Id, FoundingOfficeBadgeStatus.Active, badge.GrantedAt, false,
            agency.GovernorateId, exceeds);
    }
}

/// <summary>
/// Withdraws the badge with a mandatory reason. Idempotent for an office that does not hold it. The office, its
/// listings and its ratings are untouched; only the badge state changes and a history row is added.
/// </summary>
public sealed record RevokeFoundingOfficeCommand(Guid AgencyId, string Reason, Guid AdminUserId, string? IpAddress)
    : IRequest<FoundingOfficeChangeResultDto>;

public sealed class RevokeFoundingOfficeCommandValidator : AbstractValidator<RevokeFoundingOfficeCommand>
{
    public RevokeFoundingOfficeCommandValidator()
    {
        RuleFor(x => x.AgencyId).NotEmpty().WithMessage("معرّف المكتب مطلوب.");
        RuleFor(x => x.AdminUserId).NotEmpty().WithMessage("معرّف المسؤول مطلوب.");
        RuleFor(x => x.Reason)
            .Must(r => !string.IsNullOrWhiteSpace(r)).WithMessage("سبب سحب الشارة مطلوب.")
            .MaximumLength(FoundingOfficeEvent.ReasonMaxLength)
            .WithMessage($"سبب سحب الشارة يجب ألا يتجاوز {FoundingOfficeEvent.ReasonMaxLength} حرفًا.");
    }
}

public sealed class RevokeFoundingOfficeCommandHandler : IRequestHandler<RevokeFoundingOfficeCommand, FoundingOfficeChangeResultDto>
{
    private readonly IAgencyRepository _agencies;
    private readonly IFoundingOfficeRepository _founding;
    private readonly IUnitOfWork _uow;
    private readonly IAuditLogService _audit;
    private readonly FoundingOfficeNotifier _notifier;

    public RevokeFoundingOfficeCommandHandler(
        IAgencyRepository agencies, IFoundingOfficeRepository founding, IUnitOfWork uow,
        IAuditLogService audit, FoundingOfficeNotifier notifier)
    {
        _agencies = agencies;
        _founding = founding;
        _uow = uow;
        _audit = audit;
        _notifier = notifier;
    }

    public async Task<FoundingOfficeChangeResultDto> Handle(RevokeFoundingOfficeCommand request, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        Agency agency;
        FoundingOfficeBadge badge;
        FoundingOfficeEvent history;

        await _uow.BeginTransactionAsync(ct);
        try
        {
            await _uow.AcquireAdvisoryLockAsync(FoundingOfficeLocks.ForAgency(request.AgencyId), ct);

            agency = await _agencies.GetByIdAsync(request.AgencyId, ct)
                ?? throw new NotFoundException("Agency was not found.");

            badge = await _founding.GetBadgeForUpdateAsync(agency.Id, ct)
                ?? throw new NotFoundException("The office has never held the badge.");

            if (!badge.IsActive)
            {
                await _uow.CommitTransactionAsync(ct);
                return new FoundingOfficeChangeResultDto(agency.Id, FoundingOfficeBadgeStatus.Revoked,
                    badge.RevokedAt ?? badge.UpdatedAt, true, agency.GovernorateId, false);
            }

            history = badge.Revoke(agency, request.AdminUserId, request.Reason, now);
            await _founding.AddEventAsync(history, ct);
            await _uow.SaveChangesAsync(ct);
            await _uow.CommitTransactionAsync(ct);
        }
        catch
        {
            await _uow.RollbackTransactionAsync(ct);
            throw;
        }

        await _audit.LogAsync(
            request.AdminUserId,
            AuditActions.FoundingOfficeRevokedByAdmin,
            request.IpAddress,
            JsonSerializer.Serialize(new { agencyId = agency.Id, governorateId = agency.GovernorateId }),
            JsonSerializer.Serialize(new { agencyId = agency.Id, reason = history.Reason }),
            ct);
        await _notifier.RevokedAsync(agency, history.Id, ct);

        return new FoundingOfficeChangeResultDto(agency.Id, FoundingOfficeBadgeStatus.Revoked, now, false,
            agency.GovernorateId, false);
    }
}

/// <summary>
/// Sets, changes or (with a null count) cancels a governorate's advisory target. The target never limits a grant and
/// no target is needed to grant.
/// </summary>
public sealed record UpdateFoundingOfficeRegionalTargetCommand(int GovernorateId, int? TargetCount, Guid AdminUserId, string? IpAddress)
    : IRequest<FoundingOfficeProvinceDto>;

public sealed class UpdateFoundingOfficeRegionalTargetCommandValidator : AbstractValidator<UpdateFoundingOfficeRegionalTargetCommand>
{
    public UpdateFoundingOfficeRegionalTargetCommandValidator()
    {
        RuleFor(x => x.GovernorateId).GreaterThan(0).WithMessage("المحافظة مطلوبة.");
        RuleFor(x => x.TargetCount)
            .InclusiveBetween(1, FoundingOfficeRegionalTarget.MaxTarget)
            .When(x => x.TargetCount.HasValue)
            .WithMessage($"العدد المستهدف يجب أن يكون بين 1 و{FoundingOfficeRegionalTarget.MaxTarget}.");
    }
}

public sealed class UpdateFoundingOfficeRegionalTargetCommandHandler
    : IRequestHandler<UpdateFoundingOfficeRegionalTargetCommand, FoundingOfficeProvinceDto>
{
    private readonly IFoundingOfficeRepository _founding;
    private readonly IFoundingOfficeReader _reader;
    private readonly IUnitOfWork _uow;
    private readonly IAuditLogService _audit;

    public UpdateFoundingOfficeRegionalTargetCommandHandler(
        IFoundingOfficeRepository founding, IFoundingOfficeReader reader, IUnitOfWork uow, IAuditLogService audit)
    {
        _founding = founding;
        _reader = reader;
        _uow = uow;
        _audit = audit;
    }

    public async Task<FoundingOfficeProvinceDto> Handle(UpdateFoundingOfficeRegionalTargetCommand request, CancellationToken ct)
    {
        if (!await _founding.GovernorateExistsAsync(request.GovernorateId, ct))
            throw new NotFoundException("Governorate was not found.");

        var now = DateTime.UtcNow;
        var target = await _founding.GetTargetForUpdateAsync(request.GovernorateId, ct);
        var before = target?.TargetCount;

        if (before != request.TargetCount)
        {
            if (target is null)
                await _founding.AddTargetAsync(
                    FoundingOfficeRegionalTarget.Create(request.GovernorateId, request.TargetCount, request.AdminUserId, now), ct);
            else
                target.Set(request.TargetCount, request.AdminUserId, now);

            await _uow.SaveChangesAsync(ct);

            await _audit.LogAsync(
                request.AdminUserId,
                AuditActions.FoundingOfficeTargetChangedByAdmin,
                request.IpAddress,
                JsonSerializer.Serialize(new { governorateId = request.GovernorateId, target = before }),
                JsonSerializer.Serialize(new { governorateId = request.GovernorateId, target = request.TargetCount }),
                ct);
        }

        var rows = await _reader.GetProvincesAsync(null, "name", false, false, ct);
        return rows.First(r => r.GovernorateId == request.GovernorateId);
    }
}
