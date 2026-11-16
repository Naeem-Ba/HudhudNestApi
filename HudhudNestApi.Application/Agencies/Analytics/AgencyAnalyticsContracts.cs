using HudhudNestApi.Domain.Agencies.Enums;

namespace HudhudNestApi.Application.Agencies.Analytics;

/// <summary>
/// Who is behind a request, as far as counting goes. Everything is derived on the server (the controller):
/// the client never sends a count, an identity or a timestamp.
/// </summary>
/// <param name="VisitorToken">Opaque random id the browser/app keeps for anonymous visitors; null if absent.</param>
/// <param name="Fingerprint">Server-side fallback (network + user agent), used only with neither a user nor a token.</param>
/// <param name="IsAutomated">Known crawler or headless client according to the user agent.</param>
/// <param name="IsTestTraffic">Request carried the configured test-traffic secret.</param>
public sealed record AudienceContext(
    Guid? UserId,
    bool IsAdmin,
    string? VisitorToken,
    string? Fingerprint,
    bool IsAutomated,
    bool IsTestTraffic);

/// <summary>Owner and public visibility of an office, for counting; null when it does not exist.</summary>
public sealed record AgencyAnalyticsTarget(Guid AgencyId, string Slug, Guid OwnerUserId, bool IsPublic);

/// <param name="Counted">Whether this call added to the statistics.</param>
/// <param name="Reason">Why not, when not: test-traffic, automated, own-office, cooldown.</param>
public sealed record AgencyEventResultDto(bool Counted, string? Reason);

/// <summary>Where a QR code leads: the office page slug.</summary>
public sealed record AgencyQrResolutionDto(string Slug);

/// <summary>The office's permanent QR code; the client builds the URL (/o/{code}) from its own origin.</summary>
public sealed record AgencyQrCodeDto(string Code);

public sealed record AgencyStatsTotalsDto(int ProfileViews, int QrScans, int ContactClicks, int ListingClicks, int Shares);

public sealed record AgencyStatsDayDto(DateOnly Day, int ProfileViews, int QrScans, int ContactClicks, int ListingClicks, int Shares);

public sealed record AgencyStatsChannelDto(AgencyEventChannel Channel, int Count);

public sealed record AgencyStatsSourceDto(AgencyEventSource Source, int Count);

/// <summary>
/// An office's statistics over the last <see cref="Days"/> UTC days (today included). Counts come from the
/// per-day totals; <see cref="UniqueVisitors"/> from the 90-day ledger (distinct visitors over all event kinds).
/// </summary>
public sealed record AgencyStatsDto(
    int Days,
    DateOnly From,
    DateOnly To,
    AgencyStatsTotalsDto Totals,
    int UniqueVisitors,
    IReadOnlyList<AgencyStatsChannelDto> Contacts,
    IReadOnlyList<AgencyStatsChannelDto> Shares,
    IReadOnlyList<AgencyStatsSourceDto> ViewSources,
    IReadOnlyList<AgencyStatsDayDto> Daily);

/// <summary>One per-day total row, as read back for the statistics.</summary>
public sealed record AgencyDailyStatRow(
    DateOnly Day, AgencyProfileEventType Type, AgencyEventChannel Channel, AgencyEventSource Source, int Count);

public interface IAgencyAnalyticsRepository
{
    Task<AgencyAnalyticsTarget?> GetTargetAsync(Guid agencyId, CancellationToken ct = default);

    Task<AgencyAnalyticsTarget?> GetTargetByQrCodeAsync(string code, CancellationToken ct = default);

    /// <summary>Office the user works for (owner or member), or null.</summary>
    Task<Guid?> GetUserAgencyIdAsync(Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Inserts the ledger row and adds one to the day's total in one statement, exactly once per
    /// (office, type, channel, viewer, bucket). Returns whether this call counted.
    /// </summary>
    Task<bool> TryRecordAsync(
        Guid agencyId, AgencyProfileEventType type, AgencyEventChannel channel, AgencyEventSource source,
        string viewerKeyHash, long bucket, DateTime nowUtc, CancellationToken ct = default);

    /// <summary>Sets the QR code when the office has none yet; false when the code is taken (or one was set meanwhile).</summary>
    Task<bool> TryAssignQrCodeAsync(Guid agencyId, string code, DateTime nowUtc, CancellationToken ct = default);

    Task<string?> GetQrCodeAsync(Guid agencyId, CancellationToken ct = default);

    Task<IReadOnlyList<AgencyDailyStatRow>> GetDailyStatsAsync(Guid agencyId, DateOnly from, DateOnly to, CancellationToken ct = default);

    Task<int> CountUniqueVisitorsAsync(Guid agencyId, DateTime fromUtc, CancellationToken ct = default);

    Task<int> PurgeOlderThanAsync(DateTime cutoffUtc, int batchSize, CancellationToken ct = default);
}
