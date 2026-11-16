using FluentValidation;
using MediatR;
using HudhudNestApi.Application.Agencies.Directory;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Agencies.Entities;

namespace HudhudNestApi.Application.Agencies.Branches;

/// <summary>The fields of a branch the owner writes, shared by add and edit.</summary>
public sealed record AgencyBranchInput(
    string Name,
    int GovernorateId,
    int? DistrictId,
    int? NeighborhoodId,
    string? Address,
    string? ContactPhone,
    decimal? Latitude,
    decimal? Longitude,
    bool IsMain = false);

/// <summary>Adds a branch. The office's first branch is its main branch whatever the request says.</summary>
public sealed record AddAgencyBranchCommand(Guid AgencyId, Guid RequestingUserId, AgencyBranchInput Branch)
    : IRequest<IReadOnlyList<AgencyBranchDto>>;

/// <summary>Edits a branch. <c>IsMain = true</c> makes it the main branch; the main branch cannot be un-marked
/// directly (another branch is marked instead), so an office with branches always has one.</summary>
public sealed record UpdateAgencyBranchCommand(Guid AgencyId, Guid BranchId, Guid RequestingUserId, AgencyBranchInput Branch)
    : IRequest<IReadOnlyList<AgencyBranchDto>>;

/// <summary>Removes a branch (soft delete). Removing the main branch makes the oldest remaining one main.</summary>
public sealed record DeleteAgencyBranchCommand(Guid AgencyId, Guid BranchId, Guid RequestingUserId)
    : IRequest<IReadOnlyList<AgencyBranchDto>>;

/// <summary>
/// Rules for a branch's fields. Lengths and the coordinate pair are checked here so a bad request is a 422 that
/// names the field; the entity repeats them as invariants. The place must be a real hierarchy (district inside the
/// governorate, neighborhood inside the district), checked against the same lookups as the office form.
/// </summary>
public sealed class AgencyBranchInputValidator : AbstractValidator<AgencyBranchInput>
{
    public AgencyBranchInputValidator(ICommonLookupService lookups)
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(AgencyBranch.NameMaxLength).OverridePropertyName("name");
        RuleFor(x => x.Address).MaximumLength(AgencyBranch.AddressMaxLength).OverridePropertyName("address");
        RuleFor(x => x.ContactPhone).MaximumLength(AgencyBranch.PhoneMaxLength)
            .Matches(@"^\+?[0-9 ()\-]{6,30}$").When(x => !string.IsNullOrWhiteSpace(x.ContactPhone))
            .OverridePropertyName("contactPhone");
        RuleFor(x => x.GovernorateId).GreaterThan(0).OverridePropertyName("governorateId");
        RuleFor(x => x.Latitude).InclusiveBetween(-90m, 90m).When(x => x.Latitude.HasValue).OverridePropertyName("latitude");
        RuleFor(x => x.Longitude).InclusiveBetween(-180m, 180m).When(x => x.Longitude.HasValue).OverridePropertyName("longitude");
        RuleFor(x => x).Must(x => x.Latitude.HasValue == x.Longitude.HasValue)
            .WithMessage("خط العرض وخط الطول يأتيان معًا.").OverridePropertyName("latitude");

        RuleFor(x => x).MustAsync(async (x, ct) =>
            {
                if (x.DistrictId is not { } districtId) return true;
                if (x.GovernorateId <= 0) return false;
                return (await lookups.GetDistrictsAsync(x.GovernorateId, ct)).Any(d => d.Id == districtId);
            })
            .WithMessage("المنطقة المحددة لا تنتمي إلى المحافظة المحددة.").OverridePropertyName("districtId");

        RuleFor(x => x).MustAsync(async (x, ct) =>
            {
                if (x.NeighborhoodId is not { } neighborhoodId) return true;
                if (x.DistrictId is not { } districtId) return false;
                return (await lookups.GetNeighborhoodsAsync(districtId, ct)).Any(n => n.Id == neighborhoodId);
            })
            .WithMessage("الحي المحدد لا ينتمي إلى المنطقة المحددة.").OverridePropertyName("neighborhoodId");

        RuleFor(x => x.GovernorateId).MustAsync(async (id, ct) =>
                id <= 0 || (await lookups.GetGovernoratesAsync("SY", ct)).Any(g => g.Id == id))
            .WithMessage("المحافظة غير معروفة.").OverridePropertyName("governorateId");
    }
}

public sealed class AddAgencyBranchCommandValidator : AbstractValidator<AddAgencyBranchCommand>
{
    public AddAgencyBranchCommandValidator(ICommonLookupService lookups)
        => RuleFor(x => x.Branch).NotNull().SetValidator(new AgencyBranchInputValidator(lookups));
}

public sealed class UpdateAgencyBranchCommandValidator : AbstractValidator<UpdateAgencyBranchCommand>
{
    public UpdateAgencyBranchCommandValidator(ICommonLookupService lookups)
        => RuleFor(x => x.Branch).NotNull().SetValidator(new AgencyBranchInputValidator(lookups));
}

/// <summary>Shared owner check and response for the three branch commands.</summary>
internal static class AgencyBranchAccess
{
    public static async Task<Agency> RequireOwnedAgencyAsync(
        IAgencyRepository agencies, Guid agencyId, Guid requestingUserId, CancellationToken ct)
    {
        var agency = await agencies.GetByIdAsync(agencyId, ct);
        if (agency is null || agency.IsDeleted)
            throw new NotFoundException("Agency was not found.");

        // Same gate as UpdateAgencyCommandHandler: owning AN office is not enough, it must be THIS one.
        if (agency.OwnerUserId != requestingUserId)
            throw new ForbiddenException("Only the agency owner can manage its branches.");

        return agency;
    }

    public static IReadOnlyList<AgencyBranchDto> ToDtos(IEnumerable<AgencyBranch> branches)
        => branches
            .Where(b => !b.IsDeleted)
            .OrderByDescending(b => b.IsMain)
            .ThenBy(b => b.CreatedAt)
            .ThenBy(b => b.Id)
            .Select(b => new AgencyBranchDto(
                b.Id, b.Name, b.IsMain, b.GovernorateId, b.DistrictId, b.NeighborhoodId,
                b.Address, b.ContactPhone, b.Latitude, b.Longitude))
            .ToList();
}

public sealed class AddAgencyBranchCommandHandler : IRequestHandler<AddAgencyBranchCommand, IReadOnlyList<AgencyBranchDto>>
{
    private readonly IAgencyRepository _agencies;
    private readonly IUnitOfWork _unitOfWork;

    public AddAgencyBranchCommandHandler(IAgencyRepository agencies, IUnitOfWork unitOfWork)
    {
        _agencies = agencies;
        _unitOfWork = unitOfWork;
    }

    public async Task<IReadOnlyList<AgencyBranchDto>> Handle(AddAgencyBranchCommand request, CancellationToken ct)
    {
        await AgencyBranchAccess.RequireOwnedAgencyAsync(_agencies, request.AgencyId, request.RequestingUserId, ct);

        var branches = await _agencies.GetBranchesForUpdateAsync(request.AgencyId, ct);
        if (branches.Count >= AgencyBranch.MaxPerAgency)
            throw new ConflictException(
                $"لا يمكن أن يزيد عدد الفروع على {AgencyBranch.MaxPerAgency}.", "AGENCY_BRANCH_LIMIT");

        var now = DateTime.UtcNow;
        var input = request.Branch;
        var makeMain = branches.Count == 0 || input.IsMain;

        if (makeMain)
        {
            foreach (var other in branches) other.SetMain(false, now);
            // The partial unique index allows one main branch at a time: clear the old one first.
            if (branches.Count > 0) await _unitOfWork.SaveChangesAsync(ct);
        }

        var branch = AgencyBranch.Create(
            request.AgencyId, input.Name, input.GovernorateId, input.DistrictId, input.NeighborhoodId,
            input.Address, input.ContactPhone, input.Latitude, input.Longitude, makeMain, now);
        branch.CreatedByUserId = request.RequestingUserId;

        await _agencies.AddBranchAsync(branch, ct);
        await _unitOfWork.SaveChangesAsync(ct);

        branches.Add(branch);
        return AgencyBranchAccess.ToDtos(branches);
    }
}

public sealed class UpdateAgencyBranchCommandHandler : IRequestHandler<UpdateAgencyBranchCommand, IReadOnlyList<AgencyBranchDto>>
{
    private readonly IAgencyRepository _agencies;
    private readonly IUnitOfWork _unitOfWork;

    public UpdateAgencyBranchCommandHandler(IAgencyRepository agencies, IUnitOfWork unitOfWork)
    {
        _agencies = agencies;
        _unitOfWork = unitOfWork;
    }

    public async Task<IReadOnlyList<AgencyBranchDto>> Handle(UpdateAgencyBranchCommand request, CancellationToken ct)
    {
        await AgencyBranchAccess.RequireOwnedAgencyAsync(_agencies, request.AgencyId, request.RequestingUserId, ct);

        var branches = await _agencies.GetBranchesForUpdateAsync(request.AgencyId, ct);
        // Looked up inside THIS office's branches only: a branch id of another office is simply not found (no IDOR).
        var branch = branches.FirstOrDefault(b => b.Id == request.BranchId)
            ?? throw new NotFoundException("Branch was not found.");

        var now = DateTime.UtcNow;
        var input = request.Branch;

        if (input.IsMain && !branch.IsMain)
        {
            foreach (var other in branches.Where(b => b.Id != branch.Id)) other.SetMain(false, now);
            await _unitOfWork.SaveChangesAsync(ct);
            branch.SetMain(true, now);
        }

        branch.Update(
            input.Name, input.GovernorateId, input.DistrictId, input.NeighborhoodId,
            input.Address, input.ContactPhone, input.Latitude, input.Longitude, now);
        branch.UpdatedByUserId = request.RequestingUserId;

        await _unitOfWork.SaveChangesAsync(ct);
        return AgencyBranchAccess.ToDtos(branches);
    }
}

public sealed class DeleteAgencyBranchCommandHandler : IRequestHandler<DeleteAgencyBranchCommand, IReadOnlyList<AgencyBranchDto>>
{
    private readonly IAgencyRepository _agencies;
    private readonly IUnitOfWork _unitOfWork;

    public DeleteAgencyBranchCommandHandler(IAgencyRepository agencies, IUnitOfWork unitOfWork)
    {
        _agencies = agencies;
        _unitOfWork = unitOfWork;
    }

    public async Task<IReadOnlyList<AgencyBranchDto>> Handle(DeleteAgencyBranchCommand request, CancellationToken ct)
    {
        await AgencyBranchAccess.RequireOwnedAgencyAsync(_agencies, request.AgencyId, request.RequestingUserId, ct);

        var branches = await _agencies.GetBranchesForUpdateAsync(request.AgencyId, ct);
        var branch = branches.FirstOrDefault(b => b.Id == request.BranchId)
            ?? throw new NotFoundException("Branch was not found.");

        var now = DateTime.UtcNow;
        var wasMain = branch.IsMain;
        branch.Remove(request.RequestingUserId, now);

        if (wasMain)
        {
            // Clear the old main row first (unique partial index), then promote the oldest remaining branch.
            await _unitOfWork.SaveChangesAsync(ct);
            branches.Where(b => !b.IsDeleted).OrderBy(b => b.CreatedAt).ThenBy(b => b.Id).FirstOrDefault()?.SetMain(true, now);
        }

        await _unitOfWork.SaveChangesAsync(ct);
        return AgencyBranchAccess.ToDtos(branches);
    }
}
