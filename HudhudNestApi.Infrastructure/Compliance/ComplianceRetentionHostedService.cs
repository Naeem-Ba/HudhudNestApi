using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Leads;
using HudhudNestApi.Domain.Newsletter;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Compliance;

/// <summary>
/// Retention rules from docs/compliance/data-retention-policy.md (app repository) that no other job enforced:
/// - Newsletter requests never confirmed: the row is deleted <see cref="UnconfirmedNewsletterDaysKey"/> days
///   (default 30) after the confirmation link expired, unless the row carries earlier consent evidence
///   (a confirmation or withdrawal), which must stay.
/// - Newsletter withdrawals: the address is erased <see cref="NewsletterEvidenceDaysKey"/> days (default 1095,
///   three years) after the withdrawal; the hash (suppression) and the event trail stay.
/// - Contact-form messages: deleted <see cref="ContactMessageDaysKey"/> days (default 365) after an admin read them,
///   and in any case <see cref="ContactMessageMaxDaysKey"/> days (default 730) after they arrived.
/// - Leads (old landing-page form stored in this API): deleted <see cref="LeadDaysKey"/> days (default 365) after
///   they arrived.
/// - Public buy/rent requests (<see cref="PublicLeadClosedDaysKey"/> and <see cref="PublicLeadMaxDaysKey"/>): the personal
///   data of a request is ERASED, the row is kept so statistics stay. A request every office has closed loses its data
///   <c>PublicLeadClosedDays</c> days after its last change; any request, handled or not, loses it
///   <c>PublicLeadMaxDays</c> days after it arrived. A request an office still works on is never touched by the first rule,
///   and a request of an account under a legal hold is never touched by either. BOTH ARE OFF (0) until the owner approves
///   the periods: no guessed deletion runs.
/// A value of 0 or less switches that rule off. Postgres advisory lock: one instance sweeps at a time.
/// </summary>
public sealed class ComplianceRetentionHostedService : BackgroundService
{
    public const string UnconfirmedNewsletterDaysKey = "DataRetention:UnconfirmedNewsletterDays";
    public const string NewsletterEvidenceDaysKey = "DataRetention:NewsletterEvidenceDays";
    public const string ContactMessageDaysKey = "DataRetention:ContactMessageDays";
    public const string ContactMessageMaxDaysKey = "DataRetention:ContactMessageMaxDays";
    public const string LeadDaysKey = "DataRetention:LeadDays";
    public const string PublicLeadClosedDaysKey = "DataRetention:PublicLeadClosedDays";
    public const string PublicLeadMaxDaysKey = "DataRetention:PublicLeadMaxDays";

    private static readonly TimeSpan SweepInterval = TimeSpan.FromHours(24);
    private const int BatchSize = 1000;
    private const int MaxBatchesPerSweep = 20;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _configuration;
    private readonly ILogger<ComplianceRetentionHostedService> _logger;

    public ComplianceRetentionHostedService(
        IServiceScopeFactory scopeFactory,
        IConfiguration configuration,
        ILogger<ComplianceRetentionHostedService> logger)
    {
        _scopeFactory = scopeFactory;
        _configuration = configuration;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(20), stoppingToken); }
        catch (OperationCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Compliance retention sweep failed; will retry on the next tick.");
            }

            try { await Task.Delay(SweepInterval, stoppingToken); }
            catch (OperationCanceledException) { return; }
        }
    }

    internal sealed record SweepResult(int UnconfirmedNewsletter, int ErasedNewsletterEmails, int ContactMessages, int Leads, int ErasedPublicLeads = 0);

    internal async Task<SweepResult> RunOnceAsync(CancellationToken ct, DateTime? utcNow = null)
    {
        var now = utcNow ?? DateTime.UtcNow;
        var unconfirmedDays = _configuration.GetValue(UnconfirmedNewsletterDaysKey, 30);
        var evidenceDays = _configuration.GetValue(NewsletterEvidenceDaysKey, 1095);
        var contactDays = _configuration.GetValue(ContactMessageDaysKey, 365);
        var contactMaxDays = _configuration.GetValue(ContactMessageMaxDaysKey, 730);
        var leadDays = _configuration.GetValue(LeadDaysKey, 365);
        var publicLeadClosedDays = _configuration.GetValue(PublicLeadClosedDaysKey, 0);
        var publicLeadMaxDays = _configuration.GetValue(PublicLeadMaxDaysKey, 0);

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var result = new SweepResult(0, 0, 0, 0);
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await BackgroundJobLock.TryRunAsync(
                db.Database.GetDbConnection(),
                BackgroundJobLockKeys.ComplianceRetention,
                nameof(ComplianceRetentionHostedService),
                _logger,
                async () =>
                {
                    var unconfirmed = unconfirmedDays > 0 ? await DeleteUnconfirmedNewsletterAsync(db, now.AddDays(-unconfirmedDays), ct) : 0;
                    var erased = evidenceDays > 0 ? await EraseOldWithdrawnEmailsAsync(db, now, now.AddDays(-evidenceDays), ct) : 0;
                    var contacts = await DeleteContactMessagesAsync(db, now, contactDays, contactMaxDays, ct);
                    var leads = leadDays > 0 ? await DeleteLeadsAsync(db, now.AddDays(-leadDays), ct) : 0;
                    var erasedLeads = await ErasePublicLeadsAsync(db, now, publicLeadClosedDays, publicLeadMaxDays, ct);
                    result = new SweepResult(unconfirmed, erased, contacts, leads, erasedLeads);
                },
                ct);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }

        if (result != new SweepResult(0, 0, 0, 0, 0))
        {
            _logger.LogInformation(
                "Compliance retention: {Unconfirmed} unconfirmed newsletter requests deleted, {Erased} withdrawn addresses erased, {Contacts} contact messages and {Leads} leads deleted, {PublicLeads} public requests anonymised.",
                result.UnconfirmedNewsletter, result.ErasedNewsletterEmails, result.ContactMessages, result.Leads, result.ErasedPublicLeads);
        }

        if (result.ErasedPublicLeads > 0)
        {
            // The trail says how many were anonymised and nothing about whose data it was.
            try
            {
                var audit = scope.ServiceProvider.GetRequiredService<HudhudNestApi.Application.Common.Interfaces.IAuditLogService>();
                await audit.LogAsync(null, HudhudNestApi.Domain.Audit.Constants.AuditActions.LeadPersonalDataErased, null, null,
                    System.Text.Json.JsonSerializer.Serialize(new { count = result.ErasedPublicLeads }), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Could not write the audit entry for anonymised public requests.");
            }
        }

        return result;
    }

    private static async Task<int> DeleteUnconfirmedNewsletterAsync(AppDbContext db, DateTime expiredBefore, CancellationToken ct)
    {
        var total = 0;
        for (var i = 0; i < MaxBatchesPerSweep; i++)
        {
            var ids = db.NewsletterSubscriptions
                .Where(s => s.Status == NewsletterSubscriptionStatus.Pending &&
                            s.ConfirmationExpiresAtUtc != null &&
                            s.ConfirmationExpiresAtUtc < expiredBefore &&
                            !s.Events.Any(e => e.Type == NewsletterConsentEventType.Confirmed ||
                                               e.Type == NewsletterConsentEventType.Withdrawn))
                .OrderBy(s => s.ConfirmationExpiresAtUtc)
                .Select(s => s.Id)
                .Take(BatchSize);

            // Events go with the row (cascade); they only record a request that was never confirmed.
            var n = await db.NewsletterSubscriptions.Where(s => ids.Contains(s.Id)).ExecuteDeleteAsync(ct);
            total += n;
            if (n < BatchSize)
                break;
        }

        return total;
    }

    private static async Task<int> EraseOldWithdrawnEmailsAsync(AppDbContext db, DateTime now, DateTime withdrawnBefore, CancellationToken ct)
    {
        var total = 0;
        for (var i = 0; i < MaxBatchesPerSweep; i++)
        {
            var batch = await db.NewsletterSubscriptions
                .Include(s => s.Events)
                .Where(s => s.Status == NewsletterSubscriptionStatus.Unsubscribed &&
                            s.Email != null &&
                            s.UnsubscribedAtUtc != null &&
                            s.UnsubscribedAtUtc < withdrawnBefore)
                .OrderBy(s => s.UnsubscribedAtUtc)
                .Take(BatchSize)
                .ToListAsync(ct);

            foreach (var subscription in batch)
            {
                if (subscription.EraseEmail(ConsentMethod.RetentionPolicy, now))
                    total++;
            }

            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            if (batch.Count < BatchSize)
                break;
        }

        return total;
    }

    private static async Task<int> DeleteContactMessagesAsync(AppDbContext db, DateTime now, int readDays, int maxDays, CancellationToken ct)
    {
        if (readDays <= 0 && maxDays <= 0)
            return 0;

        var readCutoff = readDays > 0 ? now.AddDays(-readDays) : DateTime.MinValue;
        var maxCutoff = maxDays > 0 ? now.AddDays(-maxDays) : DateTime.MinValue;
        var total = 0;
        for (var i = 0; i < MaxBatchesPerSweep; i++)
        {
            var ids = db.ContactMessages.IgnoreQueryFilters()
                .Where(m => (m.ReadAt != null && m.ReadAt < readCutoff) || m.CreatedAt < maxCutoff)
                .OrderBy(m => m.CreatedAt)
                .Select(m => m.Id)
                .Take(BatchSize);
            var n = await db.ContactMessages.IgnoreQueryFilters().Where(m => ids.Contains(m.Id)).ExecuteDeleteAsync(ct);
            total += n;
            if (n < BatchSize)
                break;
        }

        return total;
    }

    /// <summary>
    /// Anonymises public buy/rent requests whose retention period ended. Idempotent: an already anonymised request is never
    /// selected again, so a re-run (or a crash halfway) changes nothing twice. Notes of the offices go first, so a crash
    /// between the two statements leaves the request selectable and the next sweep finishes it.
    /// </summary>
    internal static async Task<int> ErasePublicLeadsAsync(AppDbContext db, DateTime now, int closedDays, int maxDays, CancellationToken ct)
    {
        if (closedDays <= 0 && maxDays <= 0)
            return 0;

        var closedCutoff = closedDays > 0 ? now.AddDays(-closedDays) : DateTime.MinValue;
        var maxCutoff = maxDays > 0 ? now.AddDays(-maxDays) : DateTime.MinValue;
        var total = 0;

        for (var i = 0; i < MaxBatchesPerSweep; i++)
        {
            var ids = await db.PublicLeads
                .Where(l => l.PersonalDataErasedAt == null
                            && (l.UserId == null || !db.LegalHolds.Any(h => h.UserAccountId == l.UserId && h.ReleasedAtUtc == null))
                            && (l.CreatedAt < maxCutoff
                                || (l.UpdatedAt < closedCutoff
                                    && db.LeadAssignments.Any(a => a.LeadId == l.Id)
                                    && !db.LeadAssignments.Any(a => a.LeadId == l.Id
                                        && (a.UpdatedAt >= closedCutoff
                                            || a.Status == LeadAssignmentStatus.New
                                            || a.Status == LeadAssignmentStatus.Viewed
                                            || a.Status == LeadAssignmentStatus.Contacted
                                            || a.Status == LeadAssignmentStatus.InProgress)))))
                .OrderBy(l => l.CreatedAt)
                .Select(l => l.Id)
                .Take(BatchSize)
                .ToListAsync(ct);
            if (ids.Count == 0)
                break;

            await db.LeadAssignmentNotes
                .Where(n => db.LeadAssignments.Any(a => a.Id == n.AssignmentId && ids.Contains(a.LeadId)))
                .ExecuteUpdateAsync(s => s.SetProperty(n => n.Text, string.Empty), ct);

            // The customer's free-text remark on a lifecycle event is personal data too; the event itself (who, when, which state) stays.
            await db.LeadLifecycleEvents
                .Where(e => ids.Contains(e.LeadId) && e.Source == LeadEventSource.Customer && e.Reason != null)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.Reason, (string?)null), ct);

            var n = await db.PublicLeads
                .Where(l => ids.Contains(l.Id) && l.PersonalDataErasedAt == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(l => l.FullName, PublicLead.ErasedName)
                    .SetProperty(l => l.PhoneE164, PublicLead.ErasedPhone)
                    .SetProperty(l => l.Email, (string?)null)
                    .SetProperty(l => l.Details, (string?)null)
                    .SetProperty(l => l.ClientKeyHash, string.Empty)
                    .SetProperty(l => l.TrackingCodeHash, (string?)null)
                    .SetProperty(l => l.MarketingConsent, false)
                    .SetProperty(l => l.PersonalDataErasedAt, now)
                    .SetProperty(l => l.UpdatedAt, now), ct);
            total += n;
            if (ids.Count < BatchSize)
                break;
        }

        return total;
    }

    private static async Task<int> DeleteLeadsAsync(AppDbContext db, DateTime createdBefore, CancellationToken ct)
    {
        var total = 0;
        for (var i = 0; i < MaxBatchesPerSweep; i++)
        {
            var ids = db.Leads.IgnoreQueryFilters()
                .Where(l => l.CreatedAt < createdBefore)
                .OrderBy(l => l.CreatedAt)
                .Select(l => l.Id)
                .Take(BatchSize);
            var n = await db.Leads.IgnoreQueryFilters().Where(l => ids.Contains(l.Id)).ExecuteDeleteAsync(ct);
            total += n;
            if (n < BatchSize)
                break;
        }

        return total;
    }
}
