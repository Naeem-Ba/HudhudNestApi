using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Domain.Referrals.Entities;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Common.Interfaces;

namespace HudhudNestApi.Application.Referrals;

/// <summary>
/// Growth engine P5 settings (section "Referrals"). Every value is a commercial choice with a cautious default
/// (DECISIONS.md D-11). No reward is granted automatically: an admin records it by hand.
/// </summary>
public sealed class ReferralOptions
{
    public const string SectionName = "Referrals";

    /// <summary>Off: codes are not accepted at sign-up and the job does nothing. Existing rows stay.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The invited account must have a confirmed phone number.</summary>
    public bool RequireConfirmedPhone { get; set; } = true;

    /// <summary>The invited account must have a listing that has stayed on the market this many days.</summary>
    public int QualifyingListingDays { get; set; } = 7;

    /// <summary>A referral not qualified within this many days expires.</summary>
    public int WindowDays { get; set; } = 90;

    /// <summary>Qualified referrals one referrer can collect per 30 days; above it they are rejected.</summary>
    public int MaxQualifiedPerReferrerPer30Days { get; set; } = 10;

    /// <summary>Shown to users on the invite page; null means no reward is announced.</summary>
    public string? RewardDescriptionAr { get; set; }
    public string? RewardDescriptionEn { get; set; }
    public string? RewardDescriptionDe { get; set; }
}

public sealed record MyReferralItemDto(DateTime JoinedAt, string Status, string? Reason, bool Rewarded);

/// <summary>What a referrer sees: counts and statuses only, never who signed up.</summary>
public sealed record MyReferralsDto(
    string Code,
    int Pending,
    int Qualified,
    int Rejected,
    int Expired,
    int QualifyingListingDays,
    bool RequireConfirmedPhone,
    string? RewardAr,
    string? RewardEn,
    string? RewardDe,
    IReadOnlyList<MyReferralItemDto> Items,
    // P2-01: totals come from a database aggregate, never from the listed page.
    int Total = 0,
    int Page = 1,
    int PageSize = 100);

/// <summary>Counts per status for one referrer, straight from the database.</summary>
public sealed record ReferralStatusCounts(int Pending, int Qualified, int Rejected, int Expired)
{
    public int Total => Pending + Qualified + Rejected + Expired;
}

/// <summary>What happened to the invitation code at sign-up. Anything but <see cref="Attached"/> is explained, never silent.</summary>
public enum ReferralAttachOutcome
{
    Attached = 1,
    AlreadyReferred = 2,
    NoCode = 3,
    InvalidCode = 4,
    UnknownCode = 5,
    SelfReferral = 6,
    Disabled = 7,
    Failed = 8,
    /// <summary>The account was not created just now (only brand-new accounts can be tied to a referrer).</summary>
    NotNewAccount = 9,
}

/// <summary>Which sign-up path carried the code ("email", "phone", "google", "apple") and the client's journey id.</summary>
public sealed record ReferralAttachContext(string Method, string? JourneyId = null, bool Retry = false)
{
    /// <summary>Accepts only a plain id (hex/dash, up to 36 chars); anything else is dropped so logs cannot be polluted.</summary>
    public static string? CleanJourneyId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;
        var v = raw.Trim();
        if (v.Length is < 8 or > 36)
            return null;
        foreach (var c in v)
        {
            if (!(char.IsAsciiHexDigit(c) || c == '-'))
                return null;
        }
        return v;
    }
}

public sealed record AdminReferralDto(
    Guid Id,
    Guid ReferrerUserId,
    string ReferrerName,
    Guid ReferredUserId,
    string ReferredName,
    string Code,
    string Status,
    string? Reason,
    DateTime CreatedAt,
    DateTime? DecidedAt,
    DateTime? RewardedAt);

public sealed record AdminReferralPage(IReadOnlyList<AdminReferralDto> Items, int Total);

/// <summary>Storage and reads for referrals. Implemented in Infrastructure.</summary>
public interface IReferralStore
{
    Task<ReferralCode> GetOrCreateCodeAsync(Guid userId, DateTime nowUtc, CancellationToken ct);

    /// <summary>
    /// Links a new account to the code's owner and says what happened. Never throws: sign-up must not fail
    /// because of it. When called inside the account-creation transaction (the account row must already be
    /// saved) the referral row is written in that same transaction, so a crash cannot leave an account without
    /// its referral; a failing insert is rolled back to a savepoint and reported as <see cref="ReferralAttachOutcome.Failed"/>.
    /// The insert is idempotent (one referral per invited account), so calling it again is always safe.
    /// </summary>
    Task<ReferralAttachOutcome> AttachAtRegistrationAsync(Guid newUserId, string? code, DateTime nowUtc, CancellationToken ct,
        ReferralAttachContext? context = null);

    Task<ReferralStatusCounts> GetStatusCountsAsync(Guid referrerUserId, CancellationToken ct);
    Task<IReadOnlyList<Referral>> GetByReferrerPageAsync(Guid referrerUserId, int page, int pageSize, CancellationToken ct);
    Task<AdminReferralPage> GetAdminPageAsync(ReferralStatus? status, int page, int pageSize, CancellationToken ct);
    Task<Referral?> GetAsync(Guid id, CancellationToken ct);

    /// <summary>Records the reward once, atomically. False when it was already recorded or the referral is not qualified.</summary>
    Task<bool> TryMarkRewardedAsync(Guid id, Guid adminUserId, DateTime nowUtc, CancellationToken ct);
    Task SaveAsync(CancellationToken ct);
}

public sealed record GetMyReferralsQuery(Guid UserId, int Page = 1, int PageSize = 100) : IRequest<MyReferralsDto>;

public sealed record GetAdminReferralsQuery(ReferralStatus? Status, int Page = 1, int PageSize = 20) : IRequest<AdminReferralPage>;

public sealed record RejectReferralCommand(Guid Id, Guid AdminUserId, string Reason) : IRequest<bool>;

public sealed record MarkReferralRewardedCommand(Guid Id, Guid AdminUserId) : IRequest<bool>;

public sealed class ReferralHandlers :
    IRequestHandler<GetMyReferralsQuery, MyReferralsDto>,
    IRequestHandler<GetAdminReferralsQuery, AdminReferralPage>,
    IRequestHandler<RejectReferralCommand, bool>,
    IRequestHandler<MarkReferralRewardedCommand, bool>
{
    private const int MaxPageSize = 100;

    private readonly IReferralStore _store;
    private readonly ReferralOptions _options;
    private readonly TimeProvider _clock;
    private readonly IAuditLogService? _audit;
    private readonly ILogger<ReferralHandlers> _logger;

    public ReferralHandlers(IReferralStore store, Microsoft.Extensions.Options.IOptions<ReferralOptions> options, TimeProvider clock,
        IAuditLogService? audit = null, ILogger<ReferralHandlers>? logger = null)
    {
        _audit = audit;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<ReferralHandlers>.Instance;
        _store = store;
        _options = options.Value;
        _clock = clock;
    }

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    public async Task<MyReferralsDto> Handle(GetMyReferralsQuery q, CancellationToken ct)
    {
        var page = Math.Max(1, q.Page);
        var pageSize = Math.Clamp(q.PageSize, 1, MaxPageSize);
        var code = await _store.GetOrCreateCodeAsync(q.UserId, Now, ct);
        var counts = await _store.GetStatusCountsAsync(q.UserId, ct);
        var rows = await _store.GetByReferrerPageAsync(q.UserId, page, pageSize, ct);
        return new MyReferralsDto(
            code.Code,
            counts.Pending,
            counts.Qualified,
            counts.Rejected,
            counts.Expired,
            _options.QualifyingListingDays,
            _options.RequireConfirmedPhone,
            _options.RewardDescriptionAr,
            _options.RewardDescriptionEn,
            _options.RewardDescriptionDe,
            rows.Select(r => new MyReferralItemDto(r.CreatedAt, r.Status.ToString(), r.Reason, r.RewardedAt is not null)).ToList(),
            counts.Total,
            page,
            pageSize);
    }

    public Task<AdminReferralPage> Handle(GetAdminReferralsQuery q, CancellationToken ct) =>
        _store.GetAdminPageAsync(q.Status, Math.Max(1, q.Page), Math.Clamp(q.PageSize, 1, 100), ct);

    public async Task<bool> Handle(RejectReferralCommand c, CancellationToken ct)
    {
        var referral = await _store.GetAsync(c.Id, ct);
        if (referral is null)
            return false;
        if (referral.RewardedAt is not null)
            throw new ConflictException("Reward already recorded; it cannot be rejected now.", "REFERRAL_ALREADY_REWARDED");
        var before = referral.Status.ToString();
        referral.Reject("admin:" + (c.Reason ?? string.Empty).Trim(), Now);
        await _store.SaveAsync(ct);
        ReferralTelemetry.Rejected(_logger, referral.Id, referral.ReferrerUserId, referral.ReferredUserId, "admin");
        if (_audit is not null)
            await _audit.LogAsync(c.AdminUserId, "referral.reject", null, $"{{\"id\":\"{referral.Id}\",\"status\":\"{before}\"}}",
                $"{{\"id\":\"{referral.Id}\",\"status\":\"Rejected\"}}", ct);
        return true;
    }

    public async Task<bool> Handle(MarkReferralRewardedCommand c, CancellationToken ct)
    {
        var referral = await _store.GetAsync(c.Id, ct);
        if (referral is null)
            return false;
        if (referral.Status != ReferralStatus.Qualified)
            throw new ConflictException("Only a qualified referral can be marked as rewarded.", "REFERRAL_NOT_QUALIFIED");
        // One atomic conditional update: of any number of simultaneous or repeated requests exactly one records
        // the reward, writes the audit row and logs the event; the others get the same answer and do nothing.
        if (!await _store.TryMarkRewardedAsync(c.Id, c.AdminUserId, Now, ct))
            return true;
        ReferralTelemetry.RewardRecorded(_logger, referral.Id, referral.ReferrerUserId, referral.ReferredUserId);
        if (_audit is not null)
            await _audit.LogAsync(c.AdminUserId, "referral.rewarded", null, null, $"{{\"id\":\"{referral.Id}\"}}", ct);
        return true;
    }
}

public sealed class RejectReferralCommandValidator : AbstractValidator<RejectReferralCommand>
{
    public RejectReferralCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(200);
    }
}
