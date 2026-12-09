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
/// Work package 3: an office reporting "completed" never closes the request. Over a real database and a controllable clock:
/// the grace period, the customer's answer, closing after the grace period (never a confirmed success), the administrator's
/// close and reopen, what other offices may see, and that repeating or racing any of it changes nothing twice.
/// </summary>
public sealed class LeadClosureTests : LeadTestBase
{
    private static readonly DateTime Start = new(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc);

    private sealed class MutableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(Start);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly MutableClock _clock;

    public LeadClosureTests() : this(new MutableClock()) { }

    private LeadClosureTests(MutableClock clock) : base(
        new Dictionary<string, string?>
        {
            ["Leads:MaxOfficesPerLead"] = "2",
            ["Leads:EscalationJobEnabled"] = "false",
        },
        services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
        })
    {
        _clock = clock;
    }

    private void At(DateTime utc) => _clock.Now = new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));

    private Office _a = null!, _b = null!;
    private string _reference = null!;
    private Guid _leadId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        // Both offices cover the district, so both get the request.
        _a = await MakeOfficeAsync("a", GovA, DistrictA1);
        _b = await MakeOfficeAsync("b", GovA, DistrictA1);
        _reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));
        _leadId = await LeadIdAsync(_reference);
        Assert.Equal(2, (await AssignedAgenciesAsync(_reference)).Count);
    }

    private Task<T> InScope<T>(Func<IServiceProvider, Task<T>> work) => Factory.InScopeAsync(work);

    private async Task<Guid> AssignmentOfAsync(Office office)
        => (await Json(await As(office.Owner).GetAsync("/api/office-leads?pageSize=10"))).GetProperty("items")[0].GetProperty("assignmentId").GetGuid();

    private Task<PublicLead> LeadAsync()
        => InScope(s => s.GetRequiredService<AppDbContext>().PublicLeads.AsNoTracking().SingleAsync(l => l.Id == _leadId));

    private Task<List<LeadLifecycleEvent>> EventsAsync()
        => InScope(s => s.GetRequiredService<AppDbContext>().LeadLifecycleEvents.AsNoTracking().Where(e => e.LeadId == _leadId).OrderBy(e => e.CreatedAt).ToListAsync());

    private Task<List<LeadAssignment>> AssignmentsAsync()
        => InScope(s => s.GetRequiredService<AppDbContext>().LeadAssignments.AsNoTracking().Where(a => a.LeadId == _leadId).ToListAsync());

    private Task<int> NoticeCountAsync(NotificationType type)
        => InScope(s => s.GetRequiredService<AppDbContext>().Notifications.AsNoTracking().CountAsync(n => n.Type == type));

    private Task<LeadCustomerActionResult> CustomerAsync(LeadCustomerOutcome action, string? note = null)
        => InScope(s => s.GetRequiredService<LeadLifecycleService>().ApplyCustomerActionAsync(_leadId, action, note, CancellationToken.None));

    private async Task CompleteAsync(Office office)
    {
        var id = await AssignmentOfAsync(office);
        await Json(await As(office.Owner).PostAsJsonAsync($"/api/office-leads/{id}/status", new { status = "Completed" }));
    }

    private Task<LeadLifecycleState> StateAsync()
        => InScope(async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            var l = await db.PublicLeads.AsNoTracking().SingleAsync(x => x.Id == _leadId);
            var assignments = await db.LeadAssignments.AsNoTracking().Where(a => a.LeadId == _leadId).ToListAsync();
            return LeadLifecycle.Compute(l, assignments.Any(a => a.ViewedAt != null), assignments.Any(a => a.FirstContactedAt != null));
        });

    // ── An office reports completion ─────────────────────────────────────────

    [Fact]
    public async Task OfficeCompleted_DoesNotCloseTheRequest_StartsTheGracePeriod_AndWarnsTheOtherOfficeOnce()
    {
        await CompleteAsync(_a);

        var lead = await LeadAsync();
        Assert.Null(lead.ClosedAt);
        Assert.Equal(Start.AddDays(7), lead.GraceEndsAt);
        Assert.NotNull(lead.CompletionReportedAt);
        Assert.Equal(LeadLifecycleState.CompletedByOffice, await StateAsync());
        Assert.Equal(1, await NoticeCountAsync(NotificationType.LeadMaybeCompletedElsewhere));

        // The other office is told it may be done, with no office named, and keeps its own assignment open.
        var other = await Json(await As(_b.Owner).GetAsync($"/api/office-leads/{await AssignmentOfAsync(_b)}"));
        Assert.True(other.GetProperty("maybeCompletedElsewhere").GetBoolean());
        Assert.False(other.GetProperty("leadClosed").GetBoolean());
        Assert.DoesNotContain(_a.Owner.Id.ToString(), other.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("agencyId", other.GetRawText(), StringComparison.OrdinalIgnoreCase);

        var mine = await Json(await As(_a.Owner).GetAsync($"/api/office-leads/{await AssignmentOfAsync(_a)}"));
        Assert.True(mine.GetProperty("awaitingCustomerConfirmation").GetBoolean());

        Assert.Contains(await EventsAsync(), e => e.EventType == LeadLifecycleEventType.CompletionReported && e.Source == LeadEventSource.Office);
    }

    [Fact]
    public async Task SecondOfficeCompleting_DoesNotRestartTheGracePeriodOrNotifyAgain()
    {
        await CompleteAsync(_a);
        var first = (await LeadAsync()).GraceEndsAt;
        At(Start.AddDays(2));
        await CompleteAsync(_b);

        Assert.Equal(first, (await LeadAsync()).GraceEndsAt);
        Assert.Equal(1, await NoticeCountAsync(NotificationType.LeadMaybeCompletedElsewhere));
        Assert.Equal(2, (await AssignmentsAsync()).Count);
    }

    [Fact]
    public async Task OfficeTakingBackCompleted_WithdrawsTheGrace_NotCountedAsACustomerObjection()
    {
        await CompleteAsync(_a);
        var id = await AssignmentOfAsync(_a);
        await Json(await As(_a.Owner).PostAsJsonAsync($"/api/office-leads/{id}/status", new { status = "InProgress" }));

        var lead = await LeadAsync();
        Assert.Null(lead.GraceEndsAt);
        Assert.Null(lead.CompletionDisputedAt);
        Assert.Contains(await EventsAsync(), e => e.EventType == LeadLifecycleEventType.CompletionWithdrawn);
    }

    // ── The customer's answer ────────────────────────────────────────────────

    [Fact]
    public async Task CustomerConfirms_ClosesAsConfirmedSuccess_ClosesEveryOpenAssignment_AndLocksTheOffices()
    {
        await CompleteAsync(_a);
        var result = await CustomerAsync(LeadCustomerOutcome.AgreedWithOffice);

        Assert.True(result.Closed);
        Assert.True(result.Changed);
        Assert.Equal(LeadLifecycleState.CompletedConfirmedByCustomer, result.State);
        Assert.True(LeadLifecycle.IsConfirmedSuccess(result.State));

        var assignments = await AssignmentsAsync();
        Assert.Contains(assignments, a => a.Status == LeadAssignmentStatus.Completed);   // the office that finished keeps its own status
        Assert.Contains(assignments, a => a.Status == LeadAssignmentStatus.LeadClosed);  // the other one is told the request is closed
        Assert.Equal(2, assignments.Count);                                              // nobody got a duplicate
        Assert.Equal(1, await NoticeCountAsync(NotificationType.LeadClosedForOffice));

        var detail = await Json(await As(_b.Owner).GetAsync($"/api/office-leads/{await AssignmentOfAsync(_b)}"));
        Assert.True(detail.GetProperty("leadClosed").GetBoolean());

        // A closed request is read-only for the office.
        var id = await AssignmentOfAsync(_b);
        var status = await As(_b.Owner).PostAsJsonAsync($"/api/office-leads/{id}/status", new { status = "Contacted" });
        Assert.Equal(HttpStatusCode.Conflict, status.StatusCode);
        Assert.Contains("LEAD_CLOSED", await status.Content.ReadAsStringAsync());
        var note = await As(_b.Owner).PostAsJsonAsync($"/api/office-leads/{id}/notes", new { text = "late note" });
        Assert.Equal(HttpStatusCode.Conflict, note.StatusCode);
    }

    [Fact]
    public async Task OpeningAClosedRequest_DoesNotRecordAFirstView()
    {
        await CustomerAsync(LeadCustomerOutcome.NoLongerNeeded);
        await Json(await As(_b.Owner).GetAsync($"/api/office-leads/{await AssignmentOfAsync(_b)}"));

        Assert.All(await AssignmentsAsync(), a => Assert.Null(a.ViewedAt));
    }

    [Fact]
    public async Task CustomerClosingWithoutAnyOfficeReport_IsNotACompletedSuccess()
    {
        var result = await CustomerAsync(LeadCustomerOutcome.NoLongerNeeded);
        Assert.Equal(LeadLifecycleState.ClosedByCustomer, result.State);
        Assert.False(LeadLifecycle.IsConfirmedSuccess(result.State));
        Assert.All(await AssignmentsAsync(), a => Assert.Equal(LeadAssignmentStatus.LeadClosed, a.Status));
        Assert.Equal(2, await NoticeCountAsync(NotificationType.LeadClosedForOffice));
    }

    [Fact]
    public async Task CustomerAnswer_IsIdempotent_AndTheOppositeAnswerAfterClosingIsAConflict()
    {
        await CustomerAsync(LeadCustomerOutcome.NoLongerNeeded);
        var again = await CustomerAsync(LeadCustomerOutcome.NoLongerNeeded);
        Assert.False(again.Changed);
        Assert.Equal(2, await NoticeCountAsync(NotificationType.LeadClosedForOffice));
        Assert.Single(await EventsAsync());

        await Assert.ThrowsAsync<HudhudNestApi.Application.Common.Exceptions.ConflictException>(() => CustomerAsync(LeadCustomerOutcome.AgreedWithOffice));
        await Assert.ThrowsAsync<HudhudNestApi.Application.Common.Exceptions.ConflictException>(() => CustomerAsync(LeadCustomerOutcome.StillSearching));
    }

    [Fact]
    public async Task StillSearching_DuringGrace_CancelsTheAutomaticClose_AndKeepsTheRequestOpen()
    {
        await CompleteAsync(_a);
        var result = await CustomerAsync(LeadCustomerOutcome.StillSearching);

        Assert.True(result.Changed);
        Assert.False(result.Closed);
        var lead = await LeadAsync();
        Assert.Null(lead.GraceEndsAt);
        Assert.NotNull(lead.CompletionDisputedAt);

        // The grace period is gone, so waiting past it closes nothing.
        At(Start.AddDays(30));
        await InScope(async s => await s.GetRequiredService<LeadLifecycleService>().CloseExpiredGracesAsync(10, CancellationToken.None));
        Assert.Null((await LeadAsync()).ClosedAt);

        // Repeating it is a no-op.
        Assert.False((await CustomerAsync(LeadCustomerOutcome.StillSearching)).Changed);
    }

    [Fact]
    public async Task NotSatisfied_KeepsItOpen_TellsAdministrators_AndIgnoresADoubleClick()
    {
        await CompleteAsync(_a);
        var first = await CustomerAsync(LeadCustomerOutcome.NotSatisfiedWithContact, "  the office never <b>called</b>\u0007 back  ");
        Assert.True(first.Changed);
        Assert.False(first.Closed);

        var second = await CustomerAsync(LeadCustomerOutcome.NotSatisfiedWithContact, "again");
        Assert.False(second.Changed);

        var feedback = (await EventsAsync()).Where(e => e.EventType == LeadLifecycleEventType.CustomerFeedback).ToList();
        Assert.Single(feedback);
        Assert.DoesNotContain('\u0007', feedback[0].Reason ?? string.Empty);
        Assert.Equal(1, await NoticeCountAsync(NotificationType.LeadCustomerFeedback));
    }

    [Fact]
    public async Task ConcurrentCustomerAnswers_CloseOnce()
    {
        await CompleteAsync(_a);
        var tasks = Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            try { return (await CustomerAsync(LeadCustomerOutcome.AgreedWithOffice)).Changed; }
            catch (HudhudNestApi.Application.Common.Exceptions.ConflictException) { return false; }
        })).ToList();
        var changed = (await Task.WhenAll(tasks)).Count(c => c);

        Assert.Equal(1, changed);
        Assert.Single(await EventsAsync(), e => e.EventType == LeadLifecycleEventType.CustomerClosed);
        Assert.Equal(1, await NoticeCountAsync(NotificationType.LeadClosedForOffice));
    }

    // ── The grace period running out ─────────────────────────────────────────

    [Fact]
    public async Task GraceExpiry_ClosesAsCompletedUnconfirmed_NeverAsAConfirmedSuccess()
    {
        await CompleteAsync(_a);

        At(Start.AddDays(7).AddMinutes(-1));
        Assert.Equal(0, await InScope(s => s.GetRequiredService<LeadLifecycleService>().CloseExpiredGracesAsync(10, CancellationToken.None)));
        Assert.Null((await LeadAsync()).ClosedAt);

        At(Start.AddDays(7).AddMinutes(1));
        Assert.Equal(1, await InScope(s => s.GetRequiredService<LeadLifecycleService>().CloseExpiredGracesAsync(10, CancellationToken.None)));

        var lead = await LeadAsync();
        Assert.NotNull(lead.ClosedAt);
        Assert.Equal(LeadClosedReason.GraceExpired, lead.ClosedReason);
        Assert.Equal(LeadLifecycleState.CompletedUnconfirmed, await StateAsync());
        Assert.False(LeadLifecycle.IsConfirmedSuccess(await StateAsync()));
        Assert.Equal(1, await NoticeCountAsync(NotificationType.LeadClosedForOffice));

        // A second run changes nothing.
        Assert.Equal(0, await InScope(s => s.GetRequiredService<LeadLifecycleService>().CloseExpiredGracesAsync(10, CancellationToken.None)));
        Assert.Single(await EventsAsync(), e => e.EventType == LeadLifecycleEventType.GraceExpiredClosed);
    }

    [Fact]
    public async Task CompletedWithoutGrace_IsRepairedBySweep()
    {
        // An office completed the request but the grace start failed after the status was saved.
        var id = await AssignmentOfAsync(_a);
        await InScope(s => s.GetRequiredService<AppDbContext>().LeadAssignments.Where(a => a.Id == id)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.Status, LeadAssignmentStatus.Completed).SetProperty(a => a.CompletionReportedAt, Start)));
        Assert.Null((await LeadAsync()).GraceEndsAt);

        var started = await InScope(s => s.GetRequiredService<LeadLifecycleService>().StartMissingGracesAsync(10, CancellationToken.None));
        Assert.Equal(1, started);
        Assert.NotNull((await LeadAsync()).GraceEndsAt);
        Assert.Equal(0, await InScope(s => s.GetRequiredService<LeadLifecycleService>().StartMissingGracesAsync(10, CancellationToken.None)));
    }

    // ── Administrator ────────────────────────────────────────────────────────

    [Fact]
    public async Task AdminClose_And_Reopen_RequireAdminAndAReason_AreAudited_AndNeverDuplicateAssignments()
    {
        var outsider = await Factory.SeedUserAsync("closure-outsider");
        var url = $"/api/admin/leads/{_leadId}";

        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.PostAsJsonAsync($"{url}/close", new { reason = "long enough reason" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As(outsider).PostAsJsonAsync($"{url}/close", new { reason = "long enough reason" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As(_a.Owner).PostAsJsonAsync($"{url}/reopen", new { reason = "long enough reason" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Admin.PostAsJsonAsync($"{url}/close", new { reason = "short" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Admin.PostAsJsonAsync($"{url}/close", new { reason = new string('x', 501) })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Admin.PostAsJsonAsync($"{url}/close", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Admin.PostAsJsonAsync($"/api/admin/leads/{Guid.NewGuid()}/close", new { reason = "long enough reason" })).StatusCode);
        Assert.Null((await LeadAsync()).ClosedAt);

        var closed = await Json(await Admin.PostAsJsonAsync($"{url}/close", new { reason = "  duplicate request from the same family  " }));
        Assert.Equal("ClosedByAdmin", closed.GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await Admin.PostAsJsonAsync($"{url}/close", new { reason = "long enough reason" })).StatusCode);

        // Closed means no more offices: redistribution is refused.
        Assert.Equal(HttpStatusCode.Conflict, (await Admin.PostAsJsonAsync($"{url}/redistribute", new { extraCount = 2 })).StatusCode);

        // Reopen (a minute later on the test clock, so the history has a defined order): assignments come back to what their own dates show, and nobody is added.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Admin.PostAsJsonAsync($"{url}/reopen", new { reason = " " })).StatusCode);
        At(Start.AddMinutes(1));
        var reopened = await Json(await Admin.PostAsJsonAsync($"{url}/reopen", new { reason = "customer called to say he still needs it" }));
        Assert.Equal("NotViewed", reopened.GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await Admin.PostAsJsonAsync($"{url}/reopen", new { reason = "long enough reason" })).StatusCode);

        var assignments = await AssignmentsAsync();
        Assert.Equal(2, assignments.Count);
        Assert.All(assignments, a => Assert.Equal(LeadAssignmentStatus.New, a.Status));
        var lead = await LeadAsync();
        Assert.Null(lead.ClosedAt);
        Assert.Equal(1, lead.ReopenCount);

        var detail = await Json(await Admin.GetAsync(url));
        var events = detail.GetProperty("events").EnumerateArray().ToList();
        Assert.Equal(new[] { "AdminClosed", "AdminReopened" }, events.Select(e => e.GetProperty("type").GetString()).ToArray());
        Assert.Contains("duplicate request", events[0].GetProperty("reason").GetString());

        // Offices never see the administrator's history or reason.
        var office = await As(_a.Owner).GetStringAsync($"/api/office-leads/{await AssignmentOfAsync(_a)}");
        Assert.DoesNotContain("duplicate request", office);
        Assert.DoesNotContain("events", office, StringComparison.OrdinalIgnoreCase);

        var audits = await InScope(s => s.GetRequiredService<AppDbContext>().AuditLogs.AsNoTracking()
            .Where(a => a.Action == "LeadClosedByAdmin" || a.Action == "LeadReopenedByAdmin").CountAsync());
        Assert.Equal(2, audits);
    }

    [Fact]
    public async Task AdminList_ShowsTheDerivedState()
    {
        await CompleteAsync(_a);
        var list = await Json(await Admin.GetAsync("/api/admin/leads?pageSize=5"));
        Assert.Equal("CompletedByOffice", list.GetProperty("items")[0].GetProperty("lifecycleState").GetString());
        await CustomerAsync(LeadCustomerOutcome.AgreedWithOffice);
        list = await Json(await Admin.GetAsync("/api/admin/leads?pageSize=5"));
        Assert.Equal("CompletedConfirmedByCustomer", list.GetProperty("items")[0].GetProperty("lifecycleState").GetString());
    }

    [Fact]
    public async Task ReopenedRequest_ReturnsAssignmentsToTheirOwnState_NotToCompleted()
    {
        // Office A viewed and contacted before the customer closed it.
        var id = await AssignmentOfAsync(_a);
        await Json(await As(_a.Owner).PostAsJsonAsync($"/api/office-leads/{id}/status", new { status = "Contacted" }));
        await CustomerAsync(LeadCustomerOutcome.NoLongerNeeded);
        await Json(await Admin.PostAsJsonAsync($"/api/admin/leads/{_leadId}/reopen", new { reason = "customer changed his mind again" }));

        var a = (await AssignmentsAsync()).Single(x => x.Id == id);
        Assert.Equal(LeadAssignmentStatus.Contacted, a.Status);
        Assert.NotNull(a.FirstContactedAt);   // closing never rewrote the first-contact date
    }

    [Fact]
    public async Task RetentionErasure_RemovesTheCustomersFreeTextFromTheHistory_ButKeepsTheEvent()
    {
        await CompleteAsync(_a);
        await CustomerAsync(LeadCustomerOutcome.NotSatisfiedWithContact, "call me on a different number");
        Assert.Contains(await EventsAsync(), e => e.Reason == "call me on a different number");

        await InScope(async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            await db.PublicLeads.Where(l => l.Id == _leadId).ExecuteUpdateAsync(u => u.SetProperty(l => l.CreatedAt, Start.AddDays(-400)));
            return await HudhudNestApi.Infrastructure.Compliance.ComplianceRetentionHostedService.ErasePublicLeadsAsync(db, Start, 0, 365, CancellationToken.None);
        });

        Assert.NotNull((await LeadAsync()).PersonalDataErasedAt);
        var feedback = (await EventsAsync()).Single(e => e.EventType == LeadLifecycleEventType.CustomerFeedback);
        Assert.Null(feedback.Reason);
        // A request whose data was erased cannot be reopened or answered.
        Assert.Equal(HttpStatusCode.Conflict, (await Admin.PostAsJsonAsync($"/api/admin/leads/{_leadId}/reopen", new { reason = "long enough reason" })).StatusCode);
    }
}
