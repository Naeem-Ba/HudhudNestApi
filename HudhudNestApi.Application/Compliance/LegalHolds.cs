using FluentValidation;
using FluentValidation.Results;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Users.Interfaces;
using ValidationException = HudhudNestApi.Application.Common.Exceptions.ValidationException;
using HudhudNestApi.Domain.Compliance.Entities;
using MediatR;

namespace HudhudNestApi.Application.Compliance;

public interface ILegalHoldRepository
{
    void Add(LegalHold hold);

    Task<LegalHold?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<bool> HasActiveHoldAsync(Guid userAccountId, CancellationToken ct = default);

    Task<IReadOnlyList<LegalHold>> ListAsync(Guid? userAccountId, bool activeOnly, CancellationToken ct = default);
}

public sealed record LegalHoldDto(
    Guid Id,
    Guid UserAccountId,
    string Reason,
    Guid PlacedByUserId,
    DateTime PlacedAtUtc,
    Guid? ReleasedByUserId,
    DateTime? ReleasedAtUtc,
    bool IsActive)
{
    public static LegalHoldDto From(LegalHold hold) => new(
        hold.Id,
        hold.UserAccountId,
        hold.Reason,
        hold.PlacedByUserId,
        DateTime.SpecifyKind(hold.PlacedAtUtc, DateTimeKind.Utc),
        hold.ReleasedByUserId,
        hold.ReleasedAtUtc is { } r ? DateTime.SpecifyKind(r, DateTimeKind.Utc) : null,
        hold.IsActive);
}

/// <summary>Admin only. While active, the account's scheduled erasure does not execute.</summary>
public sealed record PlaceLegalHoldCommand(Guid UserAccountId, string Reason, Guid AdminUserId) : IRequest<LegalHoldDto>;

public sealed class PlaceLegalHoldCommandValidator : AbstractValidator<PlaceLegalHoldCommand>
{
    public PlaceLegalHoldCommandValidator()
    {
        RuleFor(x => x.UserAccountId).NotEmpty();
        RuleFor(x => x.AdminUserId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(LegalHold.MaxReasonLength);
    }
}

public sealed class PlaceLegalHoldCommandHandler : IRequestHandler<PlaceLegalHoldCommand, LegalHoldDto>
{
    private readonly ILegalHoldRepository _holds;
    private readonly IUserAccountRepository _users;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditLogService _audit;
    private readonly TimeProvider _clock;

    public PlaceLegalHoldCommandHandler(
        ILegalHoldRepository holds, IUserAccountRepository users, IUnitOfWork unitOfWork, IAuditLogService audit, TimeProvider clock)
    {
        _holds = holds;
        _users = users;
        _unitOfWork = unitOfWork;
        _audit = audit;
        _clock = clock;
    }

    public async Task<LegalHoldDto> Handle(PlaceLegalHoldCommand request, CancellationToken ct)
    {
        // An unknown account used to reach the foreign key and come back as a 500 (found while building the admin screen).
        if (await _users.GetByIdAsync(request.UserAccountId, ct) is null)
            throw new ValidationException(new[] { new ValidationFailure(nameof(request.UserAccountId), "No account has this id.") });

        var hold = LegalHold.Place(request.UserAccountId, request.Reason, request.AdminUserId, _clock.GetUtcNow().UtcDateTime);
        _holds.Add(hold);
        await _unitOfWork.SaveChangesAsync(ct);
        await _audit.LogAsync(request.AdminUserId, "LegalHoldPlaced", ipAddress: null, oldValue: null, newValue: $"UserAccount:{request.UserAccountId}", ct: ct);
        return LegalHoldDto.From(hold);
    }
}

public sealed record ReleaseLegalHoldCommand(Guid HoldId, Guid AdminUserId) : IRequest<LegalHoldDto?>;

public sealed class ReleaseLegalHoldCommandHandler : IRequestHandler<ReleaseLegalHoldCommand, LegalHoldDto?>
{
    private readonly ILegalHoldRepository _holds;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IAuditLogService _audit;
    private readonly TimeProvider _clock;

    public ReleaseLegalHoldCommandHandler(ILegalHoldRepository holds, IUnitOfWork unitOfWork, IAuditLogService audit, TimeProvider clock)
    {
        _holds = holds;
        _unitOfWork = unitOfWork;
        _audit = audit;
        _clock = clock;
    }

    public async Task<LegalHoldDto?> Handle(ReleaseLegalHoldCommand request, CancellationToken ct)
    {
        var hold = await _holds.GetByIdAsync(request.HoldId, ct);
        if (hold is null)
            return null;

        if (hold.Release(request.AdminUserId, _clock.GetUtcNow().UtcDateTime))
        {
            await _unitOfWork.SaveChangesAsync(ct);
            await _audit.LogAsync(request.AdminUserId, "LegalHoldReleased", ipAddress: null, oldValue: $"UserAccount:{hold.UserAccountId}", newValue: null, ct: ct);
        }

        return LegalHoldDto.From(hold);
    }
}

public sealed record GetLegalHoldsQuery(Guid? UserAccountId, bool ActiveOnly) : IRequest<IReadOnlyList<LegalHoldDto>>;

public sealed class GetLegalHoldsQueryHandler : IRequestHandler<GetLegalHoldsQuery, IReadOnlyList<LegalHoldDto>>
{
    private readonly ILegalHoldRepository _holds;

    public GetLegalHoldsQueryHandler(ILegalHoldRepository holds) => _holds = holds;

    public async Task<IReadOnlyList<LegalHoldDto>> Handle(GetLegalHoldsQuery request, CancellationToken ct)
        => (await _holds.ListAsync(request.UserAccountId, request.ActiveOnly, ct)).Select(LegalHoldDto.From).ToList();
}
