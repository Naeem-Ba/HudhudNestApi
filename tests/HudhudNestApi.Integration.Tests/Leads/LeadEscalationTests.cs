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
/// Work package 2: the three escalation stages over a real database and a controllable clock. Time is moved by changing the
/// clock and the request's own dates, never by waiting.
/// </summary>
public sealed class LeadEscalationTests : LeadTestBase
{
    // Sunday 2026-12-06, 09:00 UTC (12:00 in Damascus). 3 working days later is Wednesday, 5 working days later the next Sunday.
    private static readonly DateTime Sent = new(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc);

    private sealed class MutableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly MutableClock _clock;

    public LeadEscalationTests() : this(new MutableClock()) { }

    private LeadEscalationTests(MutableClock clock) : base(
        new Dictionary<string, string?>
        {
            ["Leads:MaxOfficesPerLead"] = "1",          // first round reaches one office, so escalation has others to add
            ["Leads:MaxOfficesPerLeadTotal"] = "3",
            ["Leads:EscalationJobEnabled"] = "false",   // the tests drive the service themselves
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

    /// <summary>Makes the stored request look as if it was sent at <see cref="Sent"/>.</summary>
    private async Task BackdateAsync(string reference)
    {
        await Factory.InScopeAsync(async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            await db.PublicLeads.Where(l => l.ReferenceCode == reference).ExecuteUpdateAsync(u => u
                .SetProperty(l => l.CreatedAt, Sent).SetProperty(l => l.ResponseTargetAt, (DateTime?)null));
            await db.LeadAssignments.ExecuteUpdateAsync(u => u.SetProperty(a => a.CreatedAt, Sent));
        });
    }

    private Task<LeadEscalationRunResult> RunAsync()
        => Factory.InScopeAsync(s => s.GetRequiredService<LeadEscalationService>().RunBatchAsync(CancellationToken.None));

    private Task<PublicLead> LeadAsync(string reference)
        => Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PublicLeads.AsNoTracking().SingleAsync(l => l.ReferenceCode == reference));

    private Task<int> AssignmentCountAsync()
        => Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments.CountAsync());

    private Task<List<HudhudNestApi.Domain.Notifications.Entities.Notification>> NoticesAsync(NotificationType type)
        => Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().Notifications.AsNoTracking().Where(n => n.Type == type).ToListAsync());

    private async Task MarkViewedAsync()
        => await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.ViewedAt, Sent.AddHours(1))));

    private async Task MarkContactedAsync()
        => await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.ViewedAt, Sent.AddHours(1)).SetProperty(a => a.FirstContactedAt, Sent.AddHours(2))));

    [Fact]
    public async Task SubmitSetsTheResponseTarget_AtFiveWorkingDays()
    {
        await MakeOfficeAsync("a", GovA);
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));
        var lead = await LeadAsync(reference);

        Assert.NotNull(lead.ResponseTargetAt);
        var calendar = await Factory.InScopeAsync(s => Task.FromResult(s.GetRequiredService<LeadWorkingCalendar>()));
        Assert.Equal(calendar.AddWorkingDays(lead.CreatedAt, 5), lead.ResponseTargetAt);
        // Weekends are skipped, so the target is never earlier than five calendar days. It equals exactly five days when the lead
        // arrives on a Saturday (Sunday..Thursday are the five working days), hence >= and not >.
        Assert.True(lead.ResponseTargetAt >= lead.CreatedAt.AddDays(5));
    }

    [Fact]
    public async Task Stage1_NobodyViewedAfter24Hours_AddsQualifiedOffices_OncePerWindow_AndStopsAtTwoRounds()
    {
        var a = await MakeOfficeAsync("a", GovA);
        var b = await MakeOfficeAsync("b", GovA);
        var c = await MakeOfficeAsync("c", GovA);
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));
        await BackdateAsync(reference);
        Assert.Equal(1, await AssignmentCountAsync());

        // Before 24 hours: nothing.
        At(Sent.AddHours(23));
        Assert.Equal(0, (await RunAsync()).Escalated);
        Assert.Equal(1, await AssignmentCountAsync());

        // After 24 hours: one more office (the cap of one per round), the round is counted, the administrators are told once.
        At(Sent.AddHours(25));
        var first = await RunAsync();
        Assert.Equal(1, first.Escalated);
        Assert.Equal(2, await AssignmentCountAsync());
        var lead = await LeadAsync(reference);
        Assert.Equal(1, lead.EscalationRounds);
        Assert.Equal(LeadEscalationOutcome.AddedOffices, lead.LastEscalationOutcome);
        Assert.Single(await NoticesAsync(NotificationType.LeadEscalated));

        // Running again straight away changes nothing (the next round waits another 24 hours).
        At(Sent.AddHours(26));
        Assert.Equal(0, (await RunAsync()).Escalated);
        Assert.Equal(2, await AssignmentCountAsync());

        // Round two.
        At(Sent.AddHours(51));
        Assert.Equal(1, (await RunAsync()).Escalated);
        Assert.Equal(3, await AssignmentCountAsync());

        // No round three, whatever the time.
        At(Sent.AddHours(200));
        Assert.Equal(0, (await RunAsync()).Escalated);
        Assert.Equal(3, await AssignmentCountAsync());
        Assert.Equal(2, (await LeadAsync(reference)).EscalationRounds);

        // The new offices get their notice like the first one, and the audit trail records the rounds without contact data.
        var notices = await NoticesAsync(NotificationType.LeadReceived);
        Assert.Equal(new[] { a.Owner.Id, b.Owner.Id, c.Owner.Id }.Order(), notices.Select(n => n.RecipientId).Distinct().Order());
        var audits = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().AuditLogs.AsNoTracking()
            .Where(x => x.Action == "LeadEscalated").ToListAsync());
        Assert.Equal(2, audits.Count);
        Assert.All(audits, x => Assert.DoesNotContain("Test Visitor", x.NewValue ?? ""));
    }

    [Fact]
    public async Task Stage1_NeverAddsAnOfficeTwice_NorABlockedOne()
    {
        var a = await MakeOfficeAsync("a", GovA);
        var blocked = await MakeOfficeAsync("blocked", GovA);
        var c = await MakeOfficeAsync("c", GovA);
        await Json(await Admin.PostAsJsonAsync($"/api/admin/leads/offices/{blocked.AgencyId}/block", new { reason = "test" }), HttpStatusCode.NoContent);
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));
        await BackdateAsync(reference);

        At(Sent.AddHours(25));
        await RunAsync();
        At(Sent.AddHours(51));
        await RunAsync();
        At(Sent.AddHours(80));
        await RunAsync();

        var agencies = await AssignedAgenciesAsync(reference);
        Assert.Equal(new[] { a.AgencyId, c.AgencyId }.Order(), agencies.Order());
        Assert.DoesNotContain(blocked.AgencyId, agencies);
        Assert.Equal(2, await AssignmentCountAsync());     // not more rows than offices
    }

    [Fact]
    public async Task Stage1_OnceAnOfficeHasViewedIt_NothingIsAdded()
    {
        await MakeOfficeAsync("a", GovA);
        await MakeOfficeAsync("b", GovA);
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));
        await BackdateAsync(reference);
        await MarkViewedAsync();

        At(Sent.AddHours(30));
        Assert.Equal(0, (await RunAsync()).Escalated);
        Assert.Equal(1, await AssignmentCountAsync());
    }

    [Fact]
    public async Task Stage1_TotalOfficeCapIsRespected()
    {
        for (var i = 0; i < 5; i++) await MakeOfficeAsync($"o{i}", GovA);
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));
        await BackdateAsync(reference);
        // Pretend an administrator already added two more: three offices is the total allowed in this class.
        await Json(await Admin.PostAsJsonAsync($"/api/admin/leads/{await LeadIdAsync(reference)}/redistribute", new { extraCount = 2 }));
        Assert.Equal(3, await AssignmentCountAsync());

        At(Sent.AddHours(30));
        await RunAsync();

        Assert.Equal(3, await AssignmentCountAsync());
        Assert.Equal(LeadEscalationOutcome.LimitReached, (await LeadAsync(reference)).LastEscalationOutcome);
        Assert.Equal(LeadStatus.Distributed, (await LeadAsync(reference)).Status);
    }

    [Fact]
    public async Task Stage1_NoOfficeInTheArea_KeepsTheRequestOpen_AndTellsTheAdministratorWhy()
    {
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovB));      // nobody covers GovB
        await BackdateAsync(reference);
        Assert.Equal(LeadStatus.NoEligibleOffice, (await LeadAsync(reference)).Status);
        Assert.Single(await NoticesAsync(NotificationType.LeadUnassigned));              // told at submit already

        At(Sent.AddHours(25));
        await RunAsync();

        var lead = await LeadAsync(reference);
        Assert.Equal(LeadStatus.NoEligibleOffice, lead.Status);
        Assert.Equal(LeadEscalationOutcome.NoOfficeAvailable, lead.LastEscalationOutcome);
        var notice = Assert.Single(await NoticesAsync(NotificationType.LeadEscalated));
        Assert.Contains(reference, notice.Message);

        var detail = await Json(await Admin.GetAsync($"/api/admin/leads/{lead.Id}"));
        Assert.Equal("NoOfficeAvailable", detail.GetProperty("lastEscalationOutcome").GetString());
        Assert.Equal(1, detail.GetProperty("escalationRounds").GetInt32());
    }

    [Fact]
    public async Task Stage1_AnOfficeThatAppearsLater_ReceivesTheRequestAtTheNextRound()
    {
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovB));
        await BackdateAsync(reference);
        At(Sent.AddHours(25));
        await RunAsync();
        Assert.Equal(0, await AssignmentCountAsync());

        var late = await MakeOfficeAsync("late", GovB);
        At(Sent.AddHours(51));
        await RunAsync();

        Assert.Contains(late.AgencyId, await AssignedAgenciesAsync(reference));
        Assert.Equal(LeadStatus.Distributed, (await LeadAsync(reference)).Status);
    }

    [Fact]
    public async Task Stage2_NoContactAfterThreeWorkingDays_FlagsUnhandled_NotifiesAdminAndCustomerOnce_AddsNoOffices()
    {
        await MakeOfficeAsync("a", GovA);
        await MakeOfficeAsync("b", GovA);
        var visitor = await Factory.SeedUserAsync("customer");
        var response = await As(visitor).PostAsJsonAsync("/api/public-leads", Lead(NewKey(), NewPhone(), "Buy", GovA));
        var reference = (await Json(response, HttpStatusCode.Created)).GetProperty("referenceCode").GetString()!;
        await BackdateAsync(reference);
        await MarkViewedAsync();         // viewed, so stage 1 is out of the picture

        // Tuesday evening: two working days, not three.
        At(new DateTime(2026, 12, 8, 20, 0, 0, DateTimeKind.Utc));
        Assert.Equal(0, (await RunAsync()).FlaggedUnhandled);
        Assert.False((await Json(await Admin.GetAsync("/api/admin/leads?unhandled=true"))).GetProperty("items").EnumerateArray().Any());

        // Wednesday 09:00 UTC = exactly three working days after Sunday 09:00.
        At(new DateTime(2026, 12, 9, 9, 0, 0, DateTimeKind.Utc));
        var run = await RunAsync();
        Assert.Equal(1, run.FlaggedUnhandled);
        Assert.Equal(1, run.CustomerNotices);
        Assert.Equal(1, await AssignmentCountAsync());               // stage 2 never adds offices

        var listed = await Json(await Admin.GetAsync("/api/admin/leads?unhandled=true"));
        Assert.Equal(1, listed.GetProperty("totalCount").GetInt32());
        Assert.True(listed.GetProperty("items")[0].GetProperty("isUnhandled").GetBoolean());
        Assert.Single(await NoticesAsync(NotificationType.LeadUnhandled));
        var customerNotice = Assert.Single(await NoticesAsync(NotificationType.LeadStillFollowing));
        Assert.Equal(visitor.Id, customerNotice.RecipientId);
        Assert.Contains(reference, customerNotice.Message);
        Assert.DoesNotContain("Test Visitor", customerNotice.Message);
        Assert.DoesNotContain("guarantee", customerNotice.Message, StringComparison.OrdinalIgnoreCase);

        // Again, later: nothing is repeated.
        At(new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc));
        await RunAsync();
        Assert.Single(await NoticesAsync(NotificationType.LeadUnhandled));
        Assert.Single(await NoticesAsync(NotificationType.LeadStillFollowing));
    }

    [Fact]
    public async Task Stage2_AnAnonymousVisitorWithoutEmail_IsSettledWithoutAnyChannel_AndNothingFails()
    {
        await MakeOfficeAsync("a", GovA);
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Rent", GovA));
        await BackdateAsync(reference);
        await MarkViewedAsync();

        At(new DateTime(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc));
        var run = await RunAsync();

        Assert.Equal(1, run.FlaggedUnhandled);
        Assert.Equal(0, run.Failed);
        var lead = await LeadAsync(reference);
        Assert.NotNull(lead.UnhandledSince);
        Assert.NotNull(lead.CustomerFollowUpNoticeAt);                 // settled: the tracking page carries the words
        Assert.Empty(await NoticesAsync(NotificationType.LeadStillFollowing));
    }

    [Fact]
    public async Task Stage3_ResponseTargetPassed_RecordsTheBreach_AlertsAdmin_AndNeverClosesTheRequest()
    {
        await MakeOfficeAsync("a", GovA);
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));
        await BackdateAsync(reference);
        await MarkViewedAsync();

        At(new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc));      // Saturday: four working days done
        Assert.Equal(0, (await RunAsync()).FlaggedOverdue);

        At(new DateTime(2026, 12, 13, 9, 0, 0, DateTimeKind.Utc));       // Sunday 09:00: five working days
        var run = await RunAsync();

        Assert.Equal(1, run.FlaggedOverdue);
        var lead = await LeadAsync(reference);
        Assert.NotNull(lead.ResponseTargetBreachedAt);
        Assert.Equal(LeadStatus.Distributed, lead.Status);               // still open
        var alert = Assert.Single(await NoticesAsync(NotificationType.LeadResponseOverdue));
        Assert.DoesNotContain("guarantee", alert.Message, StringComparison.OrdinalIgnoreCase);

        var list = await Json(await Admin.GetAsync($"/api/admin/leads?reference={reference}"));
        Assert.True(list.GetProperty("items")[0].GetProperty("responseOverdue").GetBoolean());

        At(new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc));
        await RunAsync();
        Assert.Single(await NoticesAsync(NotificationType.LeadResponseOverdue));
    }

    [Fact]
    public async Task ContactedRequests_AreLeftAlone_ByEveryStage()
    {
        await MakeOfficeAsync("a", GovA);
        await MakeOfficeAsync("b", GovA);
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));
        await BackdateAsync(reference);
        await MarkContactedAsync();

        At(new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc));
        var run = await RunAsync();

        Assert.Equal(0, run.Examined);
        Assert.Equal(1, await AssignmentCountAsync());
        Assert.Empty(await NoticesAsync(NotificationType.LeadUnhandled));
        Assert.Empty(await NoticesAsync(NotificationType.LeadResponseOverdue));
    }

    [Fact]
    public async Task ErasedRequests_AreNotTouched()
    {
        await MakeOfficeAsync("a", GovA);
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));
        await BackdateAsync(reference);
        await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PublicLeads
            .ExecuteUpdateAsync(u => u.SetProperty(l => l.PersonalDataErasedAt, Sent.AddDays(1))));

        At(new DateTime(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc));
        Assert.Equal(0, (await RunAsync()).Examined);
    }

    [Fact]
    public async Task SwitchedOff_DoesNothing()
    {
        // A separate host with the master switch off.
        using var off = new HudhudNestApi.Integration.Tests.Investments.InvestmentApiTestFactory(
            new Dictionary<string, string?> { ["Leads:EscalationEnabled"] = "false", ["Leads:EscalationJobEnabled"] = "false" });
        var result = await off.InScopeAsync(s => s.GetRequiredService<LeadEscalationService>().RunBatchAsync(CancellationToken.None));
        Assert.Equal(0, result.Examined);
    }

    [Fact]
    public async Task TwoInstancesRunningTogether_AddEachOfficeOnce_AndNotifyOnce()
    {
        for (var i = 0; i < 4; i++) await MakeOfficeAsync($"o{i}", GovA);
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));
        await BackdateAsync(reference);
        At(Sent.AddHours(25));

        var runs = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => RunAsync()));

        Assert.Equal(2, await AssignmentCountAsync());                       // 1 first + exactly 1 escalated
        Assert.Equal(1, (await LeadAsync(reference)).EscalationRounds);
        Assert.Single(await NoticesAsync(NotificationType.LeadEscalated));
        Assert.Equal(1, runs.Sum(r => r.Escalated));
        Assert.Equal(0, runs.Sum(r => r.Failed));
    }

    [Fact]
    public async Task ManualRedistributionAndTheJob_NeverDuplicateAnOffice()
    {
        for (var i = 0; i < 3; i++) await MakeOfficeAsync($"o{i}", GovA);
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));
        await BackdateAsync(reference);
        At(Sent.AddHours(25));
        var leadId = await LeadIdAsync(reference);

        var tasks = new List<Task>
        {
            RunAsync(),
            Admin.PostAsJsonAsync($"/api/admin/leads/{leadId}/redistribute", new { extraCount = 1 }),
            RunAsync(),
        };
        await Task.WhenAll(tasks);

        var rows = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments.AsNoTracking()
            .Select(a => a.AgencyId).ToListAsync());
        Assert.Equal(rows.Count, rows.Distinct().Count());
        Assert.True(rows.Count <= 3);
    }

    [Fact]
    public async Task AdminEndpoints_ExposeTheEscalationState_OnlyToAdministrators()
    {
        var office = await MakeOfficeAsync("a", GovA);
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));
        var leadId = await LeadIdAsync(reference);

        Assert.Equal(HttpStatusCode.Forbidden, (await As(office.Owner).GetAsync($"/api/admin/leads/{leadId}")).StatusCode);
        var detail = await Json(await Admin.GetAsync($"/api/admin/leads/{leadId}"));
        Assert.True(detail.TryGetProperty("responseTargetAt", out _));
        Assert.True(detail.TryGetProperty("escalationRounds", out _));
        // An office's own view of the same request carries none of it.
        var assignment = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments.AsNoTracking().Select(a => a.Id).SingleAsync());
        var officeView = await Json(await As(office.Owner).GetAsync($"/api/office-leads/{assignment}"));
        Assert.False(officeView.TryGetProperty("escalationRounds", out _));
        Assert.False(officeView.TryGetProperty("responseTargetAt", out _));
    }
}
