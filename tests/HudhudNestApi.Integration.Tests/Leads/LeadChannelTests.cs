using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using HudhudNestApi.Application.Leads;
using HudhudNestApi.Domain.Leads;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.Leads;

/// <summary>
/// Work package 6: the notice channels. A notice that failed after the commit is re-sent (office notices under the same keys,
/// customer notices at most a few times and never after they went out), and the administrator's channel check shows only
/// booleans and counts. A scriptable customer notifier stands in for the mail provider so a failure can be injected.
/// </summary>
public sealed class LeadChannelTests : LeadTestBase
{
    private const string SecretMarker = "SECRET-SERVICE-ACCOUNT-MARKER-DO-NOT-LEAK";
    private const string TrackingKey = "channel-test-key-0123456789-abcdefghijklmnop";

    private sealed class MutableClock : TimeProvider
    {
        // Relative to the real clock: a fixed date ends up in the past, where a request's grace period has already run out.
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class ScriptedNotifier : ILeadCustomerNotifier
    {
        public volatile LeadCustomerNoticeResult Next = LeadCustomerNoticeResult.Failed;
        public int Calls;

        /// <summary>When set, the first send reports that it started and then waits for the test to let it finish (no timing involved).</summary>
        public volatile TaskCompletionSource? Entered;
        public volatile TaskCompletionSource? Release;

        public Task<LeadCustomerNoticeResult> SendTrackingCodeAsync(LeadTrackingCodeMail mail, CancellationToken ct = default)
            => Task.FromResult(LeadCustomerNoticeResult.Delivered);
        public async Task<LeadCustomerNoticeResult> SendAsync(LeadCustomerNoticeKind kind, LeadCustomerNoticeContext context, CancellationToken ct = default)
        {
            // Only the first send waits: a second one (the bug this gate is used to catch) must fail the test, not hang it.
            if (Interlocked.Increment(ref Calls) == 1)
            {
                Entered?.TrySetResult();
                if (Release is { } gate) await gate.Task;
            }
            return Next;
        }
    }

    private readonly MutableClock _clock;
    private readonly ScriptedNotifier _notifier;

    public LeadChannelTests() : this(new MutableClock(), new ScriptedNotifier()) { }

    private LeadChannelTests(MutableClock clock, ScriptedNotifier notifier) : base(
        new Dictionary<string, string?>
        {
            ["Leads:MaxOfficesPerLead"] = "2",
            ["Leads:EscalationJobEnabled"] = "false",
            ["Leads:TrackingKeys:1"] = TrackingKey,
            ["Push:Fcm:Enabled"] = "true",
            ["Push:Fcm:ProjectId"] = "demo-project",
            ["Push:Fcm:ServiceAccountJson"] = SecretMarker,
        },
        services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
            services.RemoveAll<ILeadCustomerNotifier>();
            services.AddSingleton<ILeadCustomerNotifier>(notifier);
        })
    {
        _clock = clock;
        _notifier = notifier;
    }

    private Office _a = null!, _b = null!;
    private Guid _leadId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _a = await MakeOfficeAsync("a", GovA, DistrictA1);
        _b = await MakeOfficeAsync("b", GovA, DistrictA1);
    }

    private async Task SubmitWithEmailAndCompleteAsync() => await CompleteAsync(await SubmitWithEmailAsync());

    /// <summary>Submits a request with an e-mail address and returns the assignment office A would complete.</summary>
    private async Task<Guid> SubmitWithEmailAsync()
    {
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1, extra: new { Email = $"customer-{Token}@example.test" }));
        _leadId = await LeadIdAsync(reference);
        var list = await Json(await As(_a.Owner).GetAsync("/api/office-leads?pageSize=10"));
        return list.GetProperty("items")[0].GetProperty("assignmentId").GetGuid();
    }

    private async Task CompleteAsync(Guid assignmentId)
        => await Json(await As(_a.Owner).PostAsJsonAsync($"/api/office-leads/{assignmentId}/status", new { status = "Completed" }));

    private Task<T> InScope<T>(Func<IServiceProvider, Task<T>> work) => Factory.InScopeAsync(work);

    private Task<int> RepairAsync()
        => InScope(s => s.GetRequiredService<LeadLifecycleService>().RepairNoticesAsync(50, CancellationToken.None));

    private Task<int> EventCountAsync(LeadLifecycleEventType type)
        => InScope(s => s.GetRequiredService<AppDbContext>().LeadLifecycleEvents.AsNoTracking().CountAsync(e => e.LeadId == _leadId && e.EventType == type));

    private Task<int> EventCountAsync(LeadLifecycleEventType type, LeadCustomerNoticeKind kind)
        => InScope(s => s.GetRequiredService<AppDbContext>().LeadLifecycleEvents.AsNoTracking()
            .CountAsync(e => e.LeadId == _leadId && e.EventType == type && e.Reason == kind.ToString()));

    private Task<int> OfficeNoticeCountAsync(NotificationType type)
        => InScope(s => s.GetRequiredService<AppDbContext>().Notifications.AsNoTracking().CountAsync(n => n.Type == type));

    // ── Customer notice retries ──────────────────────────────────────────────

    [Fact]
    public async Task FailedCustomerNotice_IsRecorded_ThenRetriedOnlyAfterTheWait_AndStopsAtTheLimit()
    {
        await SubmitWithEmailAndCompleteAsync();
        Assert.Equal(1, _notifier.Calls);
        Assert.Equal(1, await EventCountAsync(LeadLifecycleEventType.CustomerNoticeFailed));

        // Too soon: nothing is re-sent.
        Assert.Equal(0, await RepairAsync());
        Assert.Equal(1, _notifier.Calls);

        for (var i = 2; i <= 3; i++)
        {
            _clock.Now = _clock.Now.AddMinutes(11);
            Assert.Equal(1, await RepairAsync());
            Assert.Equal(i, _notifier.Calls);
        }

        // Three failures is the limit; further passes leave it alone.
        _clock.Now = _clock.Now.AddMinutes(11);
        Assert.Equal(0, await RepairAsync());
        Assert.Equal(3, _notifier.Calls);
        Assert.Equal(3, await EventCountAsync(LeadLifecycleEventType.CustomerNoticeFailed));
        Assert.Equal(0, await EventCountAsync(LeadLifecycleEventType.CustomerNoticeSent));
    }

    [Fact]
    public async Task CustomerNotice_ThatWentOut_IsNeverSentAgain()
    {
        _notifier.Next = LeadCustomerNoticeResult.Delivered;
        await SubmitWithEmailAndCompleteAsync();
        Assert.Equal(1, _notifier.Calls);
        Assert.Equal(1, await EventCountAsync(LeadLifecycleEventType.CustomerNoticeSent));
        Assert.Equal(1, await EventCountAsync(LeadLifecycleEventType.CustomerNoticeSent, LeadCustomerNoticeKind.ConfirmCompletion));

        _clock.Now = _clock.Now.AddMinutes(30);
        Assert.Equal(0, await RepairAsync());
        Assert.Equal(1, _notifier.Calls);
    }

    // ── The repair pass leaves a notice alone while its first send may still be running ──────────────────────

    [Fact]
    public async Task RepairWhileTheFirstSendIsRunning_DoesNotSendTheNoticeAgain()
    {
        _notifier.Next = LeadCustomerNoticeResult.Delivered;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _notifier.Entered = entered;
        _notifier.Release = release;

        var assignmentId = await SubmitWithEmailAsync();
        var completing = CompleteAsync(assignmentId);
        try
        {
            // The completion is committed and the first send is inside the notifier, its outcome not yet recorded.
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(1, _notifier.Calls);
            Assert.Equal(0, await EventCountAsync(LeadLifecycleEventType.CustomerNoticeSent));

            Assert.Equal(0, await RepairAsync());
            Assert.Equal(1, _notifier.Calls);
        }
        finally
        {
            release.TrySetResult();
        }

        await completing;
        Assert.Equal(1, _notifier.Calls);
        Assert.Equal(1, await EventCountAsync(LeadLifecycleEventType.CustomerNoticeSent, LeadCustomerNoticeKind.ConfirmCompletion));

        // Later passes still find it delivered.
        _clock.Now = _clock.Now.AddMinutes(30);
        Assert.Equal(0, await RepairAsync());
        Assert.Equal(1, _notifier.Calls);
        Assert.Equal(1, await EventCountAsync(LeadLifecycleEventType.CustomerNoticeSent));
    }

    [Fact]
    public async Task FailedCustomerNotice_IsRepairedAsSoonAsTheCompletionIsTenMinutesOld()
    {
        await SubmitWithEmailAndCompleteAsync();
        Assert.Equal(1, await EventCountAsync(LeadLifecycleEventType.CustomerNoticeFailed, LeadCustomerNoticeKind.ConfirmCompletion));

        _notifier.Next = LeadCustomerNoticeResult.Delivered;
        _clock.Now = _clock.Now.AddMinutes(10).AddSeconds(-1);
        Assert.Equal(0, await RepairAsync());
        Assert.Equal(1, _notifier.Calls);

        _clock.Now = _clock.Now.AddSeconds(1);
        Assert.Equal(1, await RepairAsync());
        Assert.Equal(2, _notifier.Calls);
        Assert.Equal(1, await EventCountAsync(LeadLifecycleEventType.CustomerNoticeSent, LeadCustomerNoticeKind.ConfirmCompletion));
        Assert.Equal(1, await EventCountAsync(LeadLifecycleEventType.CustomerNoticeFailed, LeadCustomerNoticeKind.ConfirmCompletion));

        _clock.Now = _clock.Now.AddMinutes(30);
        Assert.Equal(0, await RepairAsync());
        Assert.Equal(2, _notifier.Calls);
    }

    [Fact]
    public async Task OfficeNotices_AreStillRepairedInsideTheCustomerNoticeWaitingTime()
    {
        await SubmitWithEmailAndCompleteAsync();          // the customer notice failed, so it is waiting for its retry
        Assert.Equal(1, await OfficeNoticeCountAsync(NotificationType.LeadMaybeCompletedElsewhere));
        await InScope(async s =>
            await s.GetRequiredService<AppDbContext>().Notifications.Where(n => n.Type == NotificationType.LeadMaybeCompletedElsewhere).ExecuteDeleteAsync());

        // Same minute as the completion: the office notice comes back at once, the customer notice is not touched.
        Assert.Equal(0, await RepairAsync());
        Assert.Equal(1, await OfficeNoticeCountAsync(NotificationType.LeadMaybeCompletedElsewhere));
        Assert.Equal(1, _notifier.Calls);
    }

    [Fact]
    public async Task NoticesOfDifferentKinds_AreCountedApart()
    {
        _notifier.Next = LeadCustomerNoticeResult.Delivered;
        await SubmitWithEmailAndCompleteAsync();
        Assert.Equal(1, await EventCountAsync(LeadLifecycleEventType.CustomerNoticeSent, LeadCustomerNoticeKind.ConfirmCompletion));
        Assert.Equal(0, await EventCountAsync(LeadLifecycleEventType.CustomerNoticeSent, LeadCustomerNoticeKind.ClosedUnconfirmed));

        // The customer never answered: the grace period ends and the request closes as completed, unconfirmed.
        _clock.Now = _clock.Now.AddDays(8);
        await InScope(s => s.GetRequiredService<LeadEscalationService>().RunBatchAsync(CancellationToken.None));

        Assert.Equal(2, _notifier.Calls);
        Assert.Equal(1, await EventCountAsync(LeadLifecycleEventType.CustomerNoticeSent, LeadCustomerNoticeKind.ConfirmCompletion));
        Assert.Equal(1, await EventCountAsync(LeadLifecycleEventType.CustomerNoticeSent, LeadCustomerNoticeKind.ClosedUnconfirmed));
        Assert.Equal(2, await EventCountAsync(LeadLifecycleEventType.CustomerNoticeSent));

        _clock.Now = _clock.Now.AddMinutes(30);
        Assert.Equal(0, await RepairAsync());
        Assert.Equal(2, _notifier.Calls);
    }

    [Fact]
    public async Task FailureThenSuccess_RecordsOneSent_AndStops()
    {
        await SubmitWithEmailAndCompleteAsync();
        _notifier.Next = LeadCustomerNoticeResult.Delivered;
        _clock.Now = _clock.Now.AddMinutes(11);
        Assert.Equal(1, await RepairAsync());
        Assert.Equal(1, await EventCountAsync(LeadLifecycleEventType.CustomerNoticeSent));

        _clock.Now = _clock.Now.AddMinutes(30);
        Assert.Equal(0, await RepairAsync());
        Assert.Equal(2, _notifier.Calls);
    }

    [Fact]
    public async Task NoChannel_IsNotAFailure_AndNothingIsRetried()
    {
        _notifier.Next = LeadCustomerNoticeResult.NoChannel;
        await SubmitWithEmailAndCompleteAsync();
        Assert.Equal(0, await EventCountAsync(LeadLifecycleEventType.CustomerNoticeFailed));

        _clock.Now = _clock.Now.AddMinutes(30);
        Assert.Equal(0, await RepairAsync());
        Assert.Equal(1, _notifier.Calls);
    }

    [Fact]
    public async Task RequestWithNoAccountAndNoEmail_IsNotRetried()
    {
        // The real notifier answers NoChannel for a request with neither an account nor an address.
        _notifier.Next = LeadCustomerNoticeResult.NoChannel;
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));
        _leadId = await LeadIdAsync(reference);
        var list = await Json(await As(_a.Owner).GetAsync("/api/office-leads?pageSize=10"));
        var id = list.GetProperty("items")[0].GetProperty("assignmentId").GetGuid();
        await Json(await As(_a.Owner).PostAsJsonAsync($"/api/office-leads/{id}/status", new { status = "Completed" }));

        _clock.Now = _clock.Now.AddMinutes(30);
        Assert.Equal(0, await RepairAsync());
    }

    // ── Office notice repair ─────────────────────────────────────────────────

    [Fact]
    public async Task LostOfficeNotice_IsRecreatedOnce_UnderTheSameKey()
    {
        _notifier.Next = LeadCustomerNoticeResult.Delivered;
        await SubmitWithEmailAndCompleteAsync();
        Assert.Equal(1, await OfficeNoticeCountAsync(NotificationType.LeadMaybeCompletedElsewhere));

        // Simulate the post-commit notice that never happened.
        await InScope(async s =>
            await s.GetRequiredService<AppDbContext>().Notifications.Where(n => n.Type == NotificationType.LeadMaybeCompletedElsewhere).ExecuteDeleteAsync());
        Assert.Equal(0, await OfficeNoticeCountAsync(NotificationType.LeadMaybeCompletedElsewhere));

        await RepairAsync();
        Assert.Equal(1, await OfficeNoticeCountAsync(NotificationType.LeadMaybeCompletedElsewhere));

        // A second pass creates nothing new: the dedupe key holds.
        await RepairAsync();
        Assert.Equal(1, await OfficeNoticeCountAsync(NotificationType.LeadMaybeCompletedElsewhere));
    }

    // ── Admin channel check ──────────────────────────────────────────────────

    [Fact]
    public async Task ChannelStatus_IsAdminOnly()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.GetAsync("/api/admin/leads/channels")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As(_a.Owner).GetAsync("/api/admin/leads/channels")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Admin.GetAsync("/api/admin/leads/channels")).StatusCode);
    }

    [Fact]
    public async Task ChannelStatus_ShowsBooleansAndCounts_NeverASecret()
    {
        var response = await Admin.GetAsync("/api/admin/leads/channels");
        var text = await response.Content.ReadAsStringAsync();
        var json = await Json(response);

        Assert.DoesNotContain(SecretMarker, text, StringComparison.Ordinal);
        Assert.DoesNotContain(TrackingKey, text, StringComparison.Ordinal);
        Assert.DoesNotContain("demo-project", text, StringComparison.Ordinal);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        Assert.True(json.GetProperty("pushConfigured").GetBoolean());
        Assert.True(json.GetProperty("trackingKeyConfigured").GetBoolean());
        Assert.Equal(2, json.GetProperty("officesTotal").GetInt32());
        Assert.Equal(0, json.GetProperty("registeredDevices").GetInt32());
        Assert.Equal(0, json.GetProperty("officesWithPushDevice").GetInt32());
        var warnings = json.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).ToList();
        Assert.Contains("NO_OFFICE_HAS_DEVICE", warnings);
        Assert.DoesNotContain("PUSH_NOT_CONFIGURED", warnings);
    }

    [Fact]
    public async Task ChannelStatus_CountsUnnotifiedAndStuckAssignments()
    {
        await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));
        // Make the assignments look like the sweep gave up on them.
        await InScope(async s =>
        {
            await s.GetRequiredService<AppDbContext>().LeadAssignments
                .ExecuteUpdateAsync(u => u.SetProperty(a => a.NotifiedAt, (DateTime?)null).SetProperty(a => a.NotifyAttempts, LeadNotificationDispatcher.MaxAttempts));
            return 0;
        });

        var json = await Json(await Admin.GetAsync("/api/admin/leads/channels"));
        Assert.Equal(2, json.GetProperty("unnotifiedAssignments").GetInt32());
        Assert.Equal(2, json.GetProperty("stuckAssignments").GetInt32());
        Assert.Contains("NOTICES_STUCK", json.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));
    }

    [Fact]
    public async Task ChannelStatus_CountsFailedCustomerNotices()
    {
        await SubmitWithEmailAndCompleteAsync();
        var json = await Json(await Admin.GetAsync("/api/admin/leads/channels"));
        Assert.Equal(1, json.GetProperty("customerNoticesFailed30Days").GetInt32());
        Assert.Contains("CUSTOMER_NOTICES_FAILED", json.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));
    }
}
