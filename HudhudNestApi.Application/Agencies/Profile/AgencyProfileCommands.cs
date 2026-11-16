using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Agencies.Directory;
using HudhudNestApi.Application.Agencies.DTOs;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Agencies.Mapping;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Profile;

namespace HudhudNestApi.Application.Agencies.Profile;

// Offices directory P4 (2026-11-16): the office's website, social links, weekly hours and cover removal.
// Owner only, like every other office edit. Each command answers with the whole office, branches included,
// so the dashboard can redraw from one response.

/// <summary>One link in a save request. An empty value removes that network.</summary>
public sealed record AgencySocialLinkInput(AgencySocialNetwork Network, string? Value);

/// <summary>Replaces the website and all social links. Networks not in the list are removed.</summary>
public sealed record SetAgencyContactLinksCommand(
    Guid AgencyId,
    Guid RequestingUserId,
    string? Website,
    IReadOnlyList<AgencySocialLinkInput> Links) : IRequest<AgencyDto>;

public sealed class SetAgencyContactLinksCommandValidator : AbstractValidator<SetAgencyContactLinksCommand>
{
    public SetAgencyContactLinksCommandValidator()
    {
        RuleFor(x => x.Website)
            .Must(w => AgencyContactLinks.TryNormalizeWebsite(w, out _))
            .WithErrorCode("AGENCY_WEBSITE_INVALID")
            .WithMessage("رابط الموقع الإلكتروني غير صالح. يُقبل رابط https فقط.");

        RuleFor(x => x.Links).NotNull();
        RuleFor(x => x.Links)
            .Must(l => l.Select(i => i.Network).Distinct().Count() == l.Count)
            .When(x => x.Links is not null)
            .WithErrorCode("AGENCY_SOCIAL_DUPLICATE")
            .WithMessage("كل شبكة مرة واحدة فقط.");

        RuleForEach(x => x.Links)
            .Must(i => Enum.IsDefined(i.Network))
            .WithErrorCode("AGENCY_SOCIAL_UNKNOWN")
            .WithMessage("شبكة غير معروفة.")
            .Must(i => !Enum.IsDefined(i.Network) || AgencyContactLinks.TryNormalize(i.Network, i.Value, out _))
            .WithErrorCode("AGENCY_SOCIAL_INVALID")
            .WithMessage((_, i) => i.Network == AgencySocialNetwork.WhatsApp
                ? "رقم واتساب يجب أن يكون دوليًا، مثل ‎+9639XXXXXXXX."
                : $"رابط {i.Network} غير صالح.");
    }
}

/// <summary>Sets the weekly opening hours (all seven days), or clears them with null.</summary>
public sealed record SetAgencyWorkingHoursCommand(
    Guid AgencyId,
    Guid RequestingUserId,
    IReadOnlyList<AgencyWorkingDay>? Days) : IRequest<AgencyDto>;

public sealed class SetAgencyWorkingHoursCommandValidator : AbstractValidator<SetAgencyWorkingHoursCommand>
{
    public SetAgencyWorkingHoursCommandValidator()
    {
        RuleFor(x => x.Days)
            .Must(d => AgencyWorkingHours.Validate(d) is null)
            .WithErrorCode("AGENCY_HOURS_INVALID")
            .WithMessage((x, _) => AgencyWorkingHours.Validate(x.Days) ?? string.Empty);
    }
}

/// <summary>Removes the cover image. The stored file is deleted after the change is saved.</summary>
public sealed record RemoveAgencyCoverCommand(Guid AgencyId, Guid RequestingUserId) : IRequest<AgencyDto>;

public sealed class AgencyProfileCommandHandler :
    IRequestHandler<SetAgencyContactLinksCommand, AgencyDto>,
    IRequestHandler<SetAgencyWorkingHoursCommand, AgencyDto>,
    IRequestHandler<RemoveAgencyCoverCommand, AgencyDto>
{
    private readonly IAgencyRepository _agencies;
    private readonly IAgencyDirectoryReader _directory;
    private readonly IMediaStorageService _storage;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<AgencyProfileCommandHandler> _logger;

    public AgencyProfileCommandHandler(
        IAgencyRepository agencies,
        IAgencyDirectoryReader directory,
        IMediaStorageService storage,
        IUnitOfWork unitOfWork,
        ILogger<AgencyProfileCommandHandler> logger)
    {
        _agencies = agencies;
        _directory = directory;
        _storage = storage;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    public async Task<AgencyDto> Handle(SetAgencyContactLinksCommand request, CancellationToken ct)
    {
        var agency = await RequireOwnedAsync(request.AgencyId, request.RequestingUserId, ct);
        var links = request.Links.ToDictionary(l => l.Network, l => l.Value);
        agency.SetContactLinks(request.Website, links, DateTime.UtcNow);
        await _unitOfWork.SaveChangesAsync(ct);
        return await ToDtoAsync(agency, ct);
    }

    public async Task<AgencyDto> Handle(SetAgencyWorkingHoursCommand request, CancellationToken ct)
    {
        var agency = await RequireOwnedAsync(request.AgencyId, request.RequestingUserId, ct);
        agency.SetWorkingHours(request.Days, DateTime.UtcNow);
        await _unitOfWork.SaveChangesAsync(ct);
        return await ToDtoAsync(agency, ct);
    }

    public async Task<AgencyDto> Handle(RemoveAgencyCoverCommand request, CancellationToken ct)
    {
        var agency = await RequireOwnedAsync(request.AgencyId, request.RequestingUserId, ct);
        var previousPublicId = agency.CoverImagePublicId;
        if (agency.CoverImageUrl is not null || previousPublicId is not null)
        {
            agency.SetCover(null, null, DateTime.UtcNow);
            await _unitOfWork.SaveChangesAsync(ct);
        }

        // Same order as the logo: forget the file only after the change is saved, and never fail the
        // request because the storage cleanup failed.
        if (!string.IsNullOrWhiteSpace(previousPublicId))
        {
            try
            {
                await _storage.DeleteImageAsync(previousPublicId, ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to delete removed agency cover. AgencyId={AgencyId}, PublicId={PublicId}",
                    agency.Id, previousPublicId);
            }
        }

        return await ToDtoAsync(agency, ct);
    }

    private async Task<Agency> RequireOwnedAsync(Guid agencyId, Guid userId, CancellationToken ct)
    {
        var agency = await _agencies.GetByIdAsync(agencyId, ct);
        if (agency is null || agency.IsDeleted)
            throw new NotFoundException("Agency was not found.");
        if (agency.OwnerUserId != userId)
            throw new ForbiddenException("Only the agency owner can change the office profile.");
        return agency;
    }

    private async Task<AgencyDto> ToDtoAsync(Agency agency, CancellationToken ct)
    {
        var members = await _agencies.GetMembersAsync(agency.Id, ct);
        return AgencyMapper.ToDto(agency, members, members.Count) with
        {
            Branches = await _directory.GetBranchesAsync(agency.Id, ct)
        };
    }
}
