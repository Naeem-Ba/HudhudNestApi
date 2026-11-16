using System.Security.Cryptography;
using FluentValidation;
using MediatR;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Listings.Views;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;

namespace HudhudNestApi.Application.Agencies.Analytics;

// ── Recording (public) ──────────────────────────────────────────────────────────────────────────

/// <summary>
/// "Someone did this on the office page." Sent by the client once per action. QR scans are not accepted
/// here: the server records them itself when /o/{code} is resolved.
/// </summary>
public sealed record RecordAgencyProfileEventCommand(
    Guid AgencyId,
    AgencyProfileEventType Type,
    AgencyEventChannel Channel,
    AgencyEventSource Source,
    AudienceContext Audience) : IRequest<AgencyEventResultDto>;

public sealed class RecordAgencyProfileEventCommandValidator : AbstractValidator<RecordAgencyProfileEventCommand>
{
    public RecordAgencyProfileEventCommandValidator()
    {
        RuleFor(x => x.AgencyId).NotEmpty();
        RuleFor(x => x.Type)
            .NotEqual(AgencyProfileEventType.QrScan)
            .WithMessage("QR scans are recorded by the server.");
        RuleFor(x => x)
            .Must(x => AgencyProfileEvent.IsValidCombination(x.Type, x.Channel, x.Source))
            .WithName("Event")
            .WithMessage("This combination of event, channel and source is not accepted.");
    }
}

public sealed class RecordAgencyProfileEventCommandHandler : IRequestHandler<RecordAgencyProfileEventCommand, AgencyEventResultDto>
{
    private readonly IAgencyAnalyticsRepository _analytics;
    private readonly IListingViewPolicy _policy;

    public RecordAgencyProfileEventCommandHandler(IAgencyAnalyticsRepository analytics, IListingViewPolicy policy)
    {
        _analytics = analytics;
        _policy = policy;
    }

    public async Task<AgencyEventResultDto> Handle(RecordAgencyProfileEventCommand request, CancellationToken ct)
    {
        // A missing or deactivated office is a 404 for everyone: the endpoint must not confirm it exists.
        var target = await _analytics.GetTargetAsync(request.AgencyId, ct);
        if (target is null || !target.IsPublic)
            throw new NotFoundException("Agency was not found.");

        return await AgencyAudienceCounter.RecordAsync(
            _analytics, _policy, target, request.Type, request.Channel, request.Source, request.Audience, ct);
    }
}

/// <summary>Resolves a printed QR code to its office and records the scan.</summary>
public sealed record ResolveAgencyQrCodeCommand(string Code, AudienceContext Audience) : IRequest<AgencyQrResolutionDto>;

public sealed class ResolveAgencyQrCodeCommandHandler : IRequestHandler<ResolveAgencyQrCodeCommand, AgencyQrResolutionDto>
{
    private readonly IAgencyAnalyticsRepository _analytics;
    private readonly IListingViewPolicy _policy;

    public ResolveAgencyQrCodeCommandHandler(IAgencyAnalyticsRepository analytics, IListingViewPolicy policy)
    {
        _analytics = analytics;
        _policy = policy;
    }

    public async Task<AgencyQrResolutionDto> Handle(ResolveAgencyQrCodeCommand request, CancellationToken ct)
    {
        // Codes are lowercase; a code typed by hand in capitals still works.
        var code = (request.Code ?? string.Empty).Trim().ToLowerInvariant();
        if (!Agency.IsValidQrCode(code))
            throw new NotFoundException("QR code was not found.");

        var target = await _analytics.GetTargetByQrCodeAsync(code, ct);
        if (target is null || !target.IsPublic)
            throw new NotFoundException("QR code was not found.");

        await AgencyAudienceCounter.RecordAsync(
            _analytics, _policy, target, AgencyProfileEventType.QrScan, AgencyEventChannel.None, AgencyEventSource.Qr,
            request.Audience, ct);

        return new AgencyQrResolutionDto(target.Slug);
    }
}

/// <summary>The counting rules shared by every office event; the same ones as the listing view counter.</summary>
internal static class AgencyAudienceCounter
{
    public static async Task<AgencyEventResultDto> RecordAsync(
        IAgencyAnalyticsRepository analytics,
        IListingViewPolicy policy,
        AgencyAnalyticsTarget target,
        AgencyProfileEventType type,
        AgencyEventChannel channel,
        AgencyEventSource source,
        AudienceContext audience,
        CancellationToken ct)
    {
        if (audience.IsTestTraffic)
            return new AgencyEventResultDto(false, "test-traffic");

        if (audience.IsAutomated)
            return new AgencyEventResultDto(false, "automated");

        // The office's own people and admins are not an audience.
        if (audience.UserId is { } userId &&
            (audience.IsAdmin || target.OwnerUserId == userId || await analytics.GetUserAgencyIdAsync(userId, ct) == target.AgencyId))
            return new AgencyEventResultDto(false, "own-office");

        var now = DateTime.UtcNow;
        var counted = await analytics.TryRecordAsync(
            target.AgencyId, type, channel, source, policy.HashViewer(Identity(audience)), policy.BucketFor(now), now, ct);

        return new AgencyEventResultDto(counted, counted ? null : "cooldown");
    }

    private static string Identity(AudienceContext audience)
    {
        if (audience.UserId is { } userId)
            return $"u:{userId:N}";

        if (RecordListingViewCommandHandler.IsValidVisitorToken(audience.VisitorToken))
            return $"v:{audience.VisitorToken}";

        return $"f:{audience.Fingerprint ?? "unknown"}";
    }
}

// ── Owner: QR code and statistics ───────────────────────────────────────────────────────────────

internal static class AgencyAnalyticsAccess
{
    public static async Task RequireOwnerAsync(IAgencyAnalyticsRepository analytics, Guid agencyId, Guid userId, CancellationToken ct)
    {
        var target = await analytics.GetTargetAsync(agencyId, ct);
        if (target is null)
            throw new NotFoundException("Agency was not found.");

        // Same gate as the other owner actions: owning AN office is not enough, it must be THIS one.
        if (target.OwnerUserId != userId)
            throw new ForbiddenException("Only the agency owner can see its QR code and statistics.");
    }
}

/// <summary>The office's permanent QR code, created on first request. Owner only.</summary>
public sealed record GetOrCreateAgencyQrCodeCommand(Guid AgencyId, Guid RequestingUserId) : IRequest<AgencyQrCodeDto>;

public sealed class GetOrCreateAgencyQrCodeCommandHandler : IRequestHandler<GetOrCreateAgencyQrCodeCommand, AgencyQrCodeDto>
{
    private const int MaxAttempts = 5;

    private readonly IAgencyAnalyticsRepository _analytics;

    public GetOrCreateAgencyQrCodeCommandHandler(IAgencyAnalyticsRepository analytics) => _analytics = analytics;

    public async Task<AgencyQrCodeDto> Handle(GetOrCreateAgencyQrCodeCommand request, CancellationToken ct)
    {
        await AgencyAnalyticsAccess.RequireOwnerAsync(_analytics, request.AgencyId, request.RequestingUserId, ct);

        var existing = await _analytics.GetQrCodeAsync(request.AgencyId, ct);
        if (existing is not null)
            return new AgencyQrCodeDto(existing);

        // 31^8 ≈ 8.5e11 codes: a collision is very unlikely, but the unique index decides, so retry a few times.
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            if (await _analytics.TryAssignQrCodeAsync(request.AgencyId, NewCode(), DateTime.UtcNow, ct))
                break;
        }

        // Re-read either way: a concurrent first request may have set it, and that code is the one to show.
        var code = await _analytics.GetQrCodeAsync(request.AgencyId, ct)
                   ?? throw new ConflictException("تعذّر إنشاء رمز QR الآن. أعد المحاولة.", "AGENCY_QR_UNAVAILABLE");
        return new AgencyQrCodeDto(code);
    }

    public static string NewCode()
        => RandomNumberGenerator.GetString(Agency.QrCodeAlphabet, Agency.QrCodeLength);
}

/// <summary>Statistics of the office over the last 7, 30 or 90 days. Owner only.</summary>
public sealed record GetAgencyStatsQuery(Guid AgencyId, Guid RequestingUserId, int Days) : IRequest<AgencyStatsDto>;

public sealed class GetAgencyStatsQueryValidator : AbstractValidator<GetAgencyStatsQuery>
{
    public static readonly int[] AllowedDays = [7, 30, 90];

    public GetAgencyStatsQueryValidator()
    {
        RuleFor(x => x.Days).Must(d => AllowedDays.Contains(d)).WithMessage("days must be 7, 30 or 90.");
    }
}

public sealed class GetAgencyStatsQueryHandler : IRequestHandler<GetAgencyStatsQuery, AgencyStatsDto>
{
    private readonly IAgencyAnalyticsRepository _analytics;

    public GetAgencyStatsQueryHandler(IAgencyAnalyticsRepository analytics) => _analytics = analytics;

    public async Task<AgencyStatsDto> Handle(GetAgencyStatsQuery request, CancellationToken ct)
    {
        await AgencyAnalyticsAccess.RequireOwnerAsync(_analytics, request.AgencyId, request.RequestingUserId, ct);

        var now = DateTime.UtcNow;
        var to = DateOnly.FromDateTime(now);
        var from = to.AddDays(-(request.Days - 1));

        var rows = await _analytics.GetDailyStatsAsync(request.AgencyId, from, to, ct);
        var unique = await _analytics.CountUniqueVisitorsAsync(
            request.AgencyId, from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), ct);

        return Build(request.Days, from, to, rows, unique);
    }

    /// <summary>Pure: turns the per-day rows into the response, with every day present (zeros included).</summary>
    public static AgencyStatsDto Build(int days, DateOnly from, DateOnly to, IReadOnlyList<AgencyDailyStatRow> rows, int unique)
    {
        int Sum(AgencyProfileEventType type, IEnumerable<AgencyDailyStatRow> source) => source.Where(r => r.Type == type).Sum(r => r.Count);

        var totals = new AgencyStatsTotalsDto(
            Sum(AgencyProfileEventType.ProfileView, rows),
            Sum(AgencyProfileEventType.QrScan, rows),
            Sum(AgencyProfileEventType.ContactClick, rows),
            Sum(AgencyProfileEventType.ListingClick, rows),
            Sum(AgencyProfileEventType.Share, rows));

        var byDay = rows.GroupBy(r => r.Day).ToDictionary(g => g.Key, g => g.ToList());
        var daily = new List<AgencyStatsDayDto>(days);
        for (var day = from; day <= to; day = day.AddDays(1))
        {
            var dayRows = byDay.TryGetValue(day, out var list) ? list : [];
            daily.Add(new AgencyStatsDayDto(
                day,
                Sum(AgencyProfileEventType.ProfileView, dayRows),
                Sum(AgencyProfileEventType.QrScan, dayRows),
                Sum(AgencyProfileEventType.ContactClick, dayRows),
                Sum(AgencyProfileEventType.ListingClick, dayRows),
                Sum(AgencyProfileEventType.Share, dayRows)));
        }

        var contacts = rows.Where(r => r.Type == AgencyProfileEventType.ContactClick)
            .GroupBy(r => r.Channel).Select(g => new AgencyStatsChannelDto(g.Key, g.Sum(r => r.Count)))
            .OrderByDescending(c => c.Count).ThenBy(c => c.Channel).ToList();
        var shares = rows.Where(r => r.Type == AgencyProfileEventType.Share)
            .GroupBy(r => r.Channel).Select(g => new AgencyStatsChannelDto(g.Key, g.Sum(r => r.Count)))
            .OrderByDescending(c => c.Count).ThenBy(c => c.Channel).ToList();
        var sources = rows.Where(r => r.Type == AgencyProfileEventType.ProfileView)
            .GroupBy(r => r.Source).Select(g => new AgencyStatsSourceDto(g.Key, g.Sum(r => r.Count)))
            .OrderByDescending(s => s.Count).ThenBy(s => s.Source).ToList();

        return new AgencyStatsDto(days, from, to, totals, unique, contacts, shares, sources, daily);
    }
}
