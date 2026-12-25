using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Moderation.Enums;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Administration;

/// <summary>
/// The review queue. A score orders the work and explains itself; it never hides, punishes or decides. The weights are a
/// starting point that has not been tested on real data, which is why the rules version is stored with every case.
/// </summary>
internal sealed class ModerationCaseService : IModerationCaseService
{
    public const string RulesVersion = "2026-12-a";

    /// <summary>An office with more public listings than this needs a central clean-up, not thousands of queue items.</summary>
    internal const int MaxOfficeListings = 200;

    private static readonly TimeSpan PriorRestrictionWindow = TimeSpan.FromDays(180);
    private static readonly TimeSpan RelocationWindow = TimeSpan.FromDays(30);

    private readonly AppDbContext _db;
    private readonly TimeProvider _clock;
    private readonly RegionalAdministrationOptions _options;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<ModerationCaseService> _logger;

    public ModerationCaseService(
        AppDbContext db, TimeProvider clock, IOptionsSnapshot<RegionalAdministrationOptions> options, IServiceScopeFactory scopes,
        ILogger<ModerationCaseService> logger) : this(db, clock, options.Value, scopes, logger)
    {
    }

    private ModerationCaseService(
        AppDbContext db, TimeProvider clock, RegionalAdministrationOptions options, IServiceScopeFactory scopes,
        ILogger<ModerationCaseService> logger)
    {
        _scopes = scopes;
        _db = db;
        _clock = clock;
        _options = options;
        _logger = logger;
    }

    private sealed record Signal(string Code, int Points);

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    public async Task<ModerationCase?> FindOpenAsync(AdministrativeTarget target, CancellationToken ct)
    {
        var (property, stay, agency, provider) = (target.PropertyId, target.ShortStayListingId, target.AgencyId, target.ServiceProviderId);
        await _db.ModerationCases.Where(c => c.PropertyId == property && c.ShortStayListingId == stay && c.AgencyId == agency
            && c.ServiceProviderId == provider && (c.Status == ModerationCaseStatus.Open || c.Status == ModerationCaseStatus.InReview
                || c.Status == ModerationCaseStatus.Referred)).LoadAsync(ct);
        return _db.ModerationCases.Local.SingleOrDefault(c => c.IsOpen && c.Target == target);
    }

    /// <summary>Opened by a person, so it does not depend on the automatic rules being switched on.</summary>
    public ModerationCase OpenManually(AdministrativeTarget target, string trigger)
    {
        var item = ModerationCase.Open(target, trigger, ModerationRiskTier.High, 50, Serialize([new(trigger, 50)]), RulesVersion,
            Now + DueIn(ModerationRiskTier.High), Now);
        _db.ModerationCases.Add(item);
        return item;
    }

    public async Task EvaluateAsync(AdministrativeTarget target, string trigger, CancellationToken ct = default)
    {
        if (!_options.RiskCasesEnabled) return;
        try
        {
            // A context of its own: the caller's may still track things, and must not be left dirty if this fails.
            await using var scope = _scopes.CreateAsyncScope();
            var own = new ModerationCaseService(
                scope.ServiceProvider.GetRequiredService<AppDbContext>(), _clock, _options, _scopes, _logger);
            if (await own.ScoreListingAsync(target, ct) is not { } signals) return;
            await own.OpenOrRaiseAsync(target, trigger, signals, ct);
            await own._db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Risk evaluation failed. Type={Type}, ResourceId={ResourceId}, Trigger={Trigger}", target.Type, target.Id, trigger);
        }
    }

    /// <summary>
    /// A rejected or suspended office keeps what is already public, so each public listing is queued in its own
    /// governorate, which can be another one than the office's.
    /// </summary>
    public async Task OpenForOfficeListingsAsync(Guid agencyId, string trigger, CancellationToken ct)
    {
        if (!_options.RiskCasesEnabled) return;
        var properties = await _db.Properties.AsNoTracking().Where(p => p.AgencyId == agencyId && p.IsPublished)
            .OrderBy(p => p.Id).Select(p => p.Id).Take(MaxOfficeListings + 1).ToListAsync(ct);
        var stays = await _db.ShortStayListings.AsNoTracking().Where(l => l.AgencyId == agencyId && l.IsPublished)
            .OrderBy(l => l.Id).Select(l => l.Id).Take(MaxOfficeListings + 1).ToListAsync(ct);
        if (properties.Count > MaxOfficeListings || stays.Count > MaxOfficeListings)
            _logger.LogWarning("Office {AgencyId} has more than {Max} public listings of one kind; only the first ones were queued.", agencyId, MaxOfficeListings);

        foreach (var target in properties.Take(MaxOfficeListings).Select(id => new AdministrativeTarget(AdministrativeResourceType.Property, id))
            .Concat(stays.Take(MaxOfficeListings).Select(id => new AdministrativeTarget(AdministrativeResourceType.ShortStay, id))))
            await OpenOrRaiseAsync(target, trigger, [new("OFFICE_SUSPENDED", 40)], ct);
    }

    private async Task OpenOrRaiseAsync(AdministrativeTarget target, string trigger, IReadOnlyList<Signal> signals, CancellationToken ct)
    {
        var score = signals.Sum(s => s.Points);
        var tier = TierOf(score);
        if (tier == ModerationRiskTier.Low) return;

        var due = Now + DueIn(tier);
        if (await FindOpenAsync(target, ct) is { } open)
        {
            open.Raise(tier, score, Serialize(signals), due);
            return;
        }
        _db.ModerationCases.Add(ModerationCase.Open(target, trigger, tier, score, Serialize(signals), RulesVersion, due, Now));
    }

    private async Task<IReadOnlyList<Signal>?> ScoreListingAsync(AdministrativeTarget target, CancellationToken ct)
    {
        var (propertyId, stayId) = (target.PropertyId, target.ShortStayListingId);
        var listing = propertyId is not null
            ? await _db.Properties.AsNoTracking().Where(p => p.Id == propertyId).Select(p => new { p.OwnerId, p.AgencyId }).SingleOrDefaultAsync(ct)
            : stayId is not null
                ? await _db.ShortStayListings.AsNoTracking().Where(l => l.Id == stayId).Select(l => new { l.OwnerId, l.AgencyId }).SingleOrDefaultAsync(ct)
                : null;
        if (listing is null) return null;

        var signals = new List<Signal>();
        var reports = await _db.ListingReports.AsNoTracking()
            .Where(r => r.PropertyId == propertyId && r.ShortStayListingId == stayId
                && r.Status != ListingReportStatus.Resolved && r.Status != ListingReportStatus.Dismissed)
            .Select(r => new { r.ReporterUserId, r.Priority }).ToListAsync(ct);
        if (reports.Exists(r => r.Priority >= ListingReportPriority.High)) signals.Add(new("OPEN_HIGH_REPORT", 60));
        if (reports.Select(r => r.ReporterUserId).Distinct().Count() >= 3) signals.Add(new("MANY_REPORTERS", 60));

        var since = Now - PriorRestrictionWindow;
        var ownerId = listing.OwnerId;
        var agencyId = listing.AgencyId;
        if (await _db.AdministrativeRestrictions.AsNoTracking().AnyAsync(r => r.Authority != RestrictionAuthority.System && r.ImposedAt >= since
                && ((agencyId != null && r.AgencyId == agencyId)
                    || _db.Properties.Any(p => p.Id == r.PropertyId && p.OwnerId == ownerId)
                    || _db.ShortStayListings.Any(l => l.Id == r.ShortStayListingId && l.OwnerId == ownerId)), ct))
            signals.Add(new("PRIOR_RESTRICTION", 40));

        if (agencyId is not null && await _db.Agencies.AsNoTracking().AnyAsync(a => a.Id == agencyId
                && (a.ApprovalStatus == AgencyApprovalStatus.Rejected
                    || _db.AdministrativeRestrictions.Any(r => r.AgencyId == a.Id && r.LiftedAt == null)), ct))
            signals.Add(new("OFFICE_SUSPENDED", 40));

        var relocatedSince = Now - RelocationWindow;
        if (await _db.JurisdictionChanges.AsNoTracking().AnyAsync(j => j.PropertyId == propertyId && j.ShortStayListingId == stayId
                && j.AgencyId == null && j.ServiceProviderId == null && j.ActorKind == JurisdictionChangeActor.Owner
                && j.FromGovernorateId != null && j.OccurredAt >= relocatedSince, ct))
            signals.Add(new("RECENT_RELOCATION", 25));
        return signals;
    }

    private static ModerationRiskTier TierOf(int score) => score switch
    {
        >= 80 => ModerationRiskTier.Critical,
        >= 50 => ModerationRiskTier.High,
        >= 25 => ModerationRiskTier.Medium,
        _ => ModerationRiskTier.Low,
    };

    private static TimeSpan DueIn(ModerationRiskTier tier) => TimeSpan.FromHours(tier switch
    {
        ModerationRiskTier.Critical => 24,
        ModerationRiskTier.High => 48,
        _ => 120,
    });

    private static string Serialize(IReadOnlyList<Signal> signals) => JsonSerializer.Serialize(signals, AdministrativeDecisionRecorder.Json);
}
