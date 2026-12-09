using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using HudhudNestApi.Application.Leads;
using HudhudNestApi.Domain.Leads;

namespace HudhudNestApi.Integration.Tests.Leads;

/// <summary>
/// Work package 8: the administrator's lifecycle metrics. What matters most is the honesty of the numbers: "completed by an office"
/// is never added to "confirmed by the customer", a grace-period close is its own bucket, and nothing personal is in the answer.
/// </summary>
public sealed class LeadMetricsTests : LeadTestBase
{
    private static readonly DateTime Start = new(2026, 12, 6, 9, 0, 0, DateTimeKind.Utc);

    private sealed class MutableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(Start);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly MutableClock _clock;

    public LeadMetricsTests() : this(new MutableClock()) { }

    private LeadMetricsTests(MutableClock clock) : base(
        new Dictionary<string, string?> { ["Leads:MaxOfficesPerLead"] = "2", ["Leads:EscalationJobEnabled"] = "false" },
        services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
        })
    {
        _clock = clock;
    }

    private Office _a = null!, _b = null!;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _a = await MakeOfficeAsync("a", GovA, DistrictA1);
        _b = await MakeOfficeAsync("b", GovA, DistrictA1);
    }

    private async Task<Guid> NewLeadAsync(string kind = "Buy", int? gov = null, int? district = null, HttpStatusCode expected = HttpStatusCode.Created)
    {
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), kind, gov ?? GovA, district ?? DistrictA1), expected);
        return await LeadIdAsync(reference);
    }

    private async Task<Guid> AssignmentOf(Office office, int index = 0)
        => (await Json(await As(office.Owner).GetAsync("/api/office-leads?pageSize=50"))).GetProperty("items")[index].GetProperty("assignmentId").GetGuid();

    private async Task OfficeSetAsync(Office office, Guid assignmentId, string status)
        => await Json(await As(office.Owner).PostAsJsonAsync($"/api/office-leads/{assignmentId}/status", new { status }));

    private async Task<JsonElement> MetricsAsync(int days = 30) => await Json(await Admin.GetAsync($"/api/admin/leads/metrics?days={days}"));

    private static JsonElement OfficeRow(JsonElement metrics, Office office)
        => metrics.GetProperty("byOffice").EnumerateArray().Single(r => r.GetProperty("agencyId").GetGuid() == office.AgencyId);

    [Fact]
    public async Task Metrics_AreAdminOnly()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.GetAsync("/api/admin/leads/metrics")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As(_a.Owner).GetAsync("/api/admin/leads/metrics")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Admin.GetAsync("/api/admin/leads/metrics")).StatusCode);
    }

    [Fact]
    public async Task EmptyPeriod_GivesZerosNotErrors()
    {
        var m = await MetricsAsync();
        Assert.Equal(0, m.GetProperty("overall").GetProperty("leads").GetInt32());
        Assert.Equal(JsonValueKind.Null, m.GetProperty("overall").GetProperty("avgFirstContactMinutes").ValueKind);
        Assert.Empty(m.GetProperty("byOffice").EnumerateArray());
    }

    [Fact]
    public async Task CompletedByOffice_IsNotConfirmed_UntilTheCustomerSaysSo()
    {
        var leadId = await NewLeadAsync();
        await OfficeSetAsync(_a, await AssignmentOf(_a), "Completed");

        var before = (await MetricsAsync()).GetProperty("overall");
        Assert.Equal(1, before.GetProperty("completedByOffice").GetInt32());
        Assert.Equal(0, before.GetProperty("confirmedByCustomer").GetInt32());
        Assert.Equal(1, before.GetProperty("stillOpen").GetInt32());

        await Factory.InScopeAsync(s => s.GetRequiredService<LeadLifecycleService>()
            .ApplyCustomerActionAsync(leadId, LeadCustomerOutcome.AgreedWithOffice, null, CancellationToken.None));

        var after = await MetricsAsync();
        var overall = after.GetProperty("overall");
        Assert.Equal(1, overall.GetProperty("confirmedByCustomer").GetInt32());
        Assert.Equal(0, overall.GetProperty("stillOpen").GetInt32());
        Assert.Equal(1, OfficeRow(after, _a).GetProperty("confirmedByCustomer").GetInt32());
        Assert.Equal(0, OfficeRow(after, _b).GetProperty("confirmedByCustomer").GetInt32());
        Assert.Equal(0, OfficeRow(after, _b).GetProperty("completedByOffice").GetInt32());
    }

    [Fact]
    public async Task GraceExpiry_IsItsOwnBucket_NeverAConfirmedSuccess()
    {
        await NewLeadAsync();
        await OfficeSetAsync(_a, await AssignmentOf(_a), "Completed");
        _clock.Now = new DateTimeOffset(Start.AddDays(8));
        await Factory.InScopeAsync(s => s.GetRequiredService<LeadLifecycleService>().CloseExpiredGracesAsync(10, CancellationToken.None));

        var m = await MetricsAsync();
        var o = m.GetProperty("overall");
        Assert.Equal(1, o.GetProperty("completedUnconfirmed").GetInt32());
        Assert.Equal(0, o.GetProperty("confirmedByCustomer").GetInt32());
        Assert.Equal(1, o.GetProperty("completedByOffice").GetInt32());
        Assert.Equal(1, OfficeRow(m, _a).GetProperty("completedUnconfirmed").GetInt32());
    }

    [Fact]
    public async Task TwoOfficesBothCompleted_CustomerAgreement_IsNotAttributedToEither()
    {
        var leadId = await NewLeadAsync();
        await OfficeSetAsync(_a, await AssignmentOf(_a), "Completed");
        await OfficeSetAsync(_b, await AssignmentOf(_b), "Completed");
        await Factory.InScopeAsync(s => s.GetRequiredService<LeadLifecycleService>()
            .ApplyCustomerActionAsync(leadId, LeadCustomerOutcome.AgreedWithOffice, null, CancellationToken.None));

        var m = await MetricsAsync();
        Assert.Equal(1, m.GetProperty("overall").GetProperty("confirmedByCustomer").GetInt32());
        Assert.Equal(0, OfficeRow(m, _a).GetProperty("confirmedByCustomer").GetInt32());
        Assert.Equal(0, OfficeRow(m, _b).GetProperty("confirmedByCustomer").GetInt32());
    }

    [Fact]
    public async Task ContactTimes_AverageFromTheRequestToTheFirstContact_AndByKind()
    {
        await NewLeadAsync("Buy");
        await NewLeadAsync("Rent");
        await OfficeSetAsync(_a, await AssignmentOf(_a, 0), "Contacted");
        // The office handlers stamp the real time; fix the contact moment to exactly 30 minutes after the request so the average is checkable.
        await Factory.InScopeAsync(async s =>
        {
            var db = s.GetRequiredService<HudhudNestApi.Infrastructure.Persistence.AppDbContext>();
            var contacted = await db.LeadAssignments.Where(a => a.FirstContactedAt != null).SingleAsync();
            var created = await db.PublicLeads.Where(l => l.Id == contacted.LeadId).Select(l => l.CreatedAt).SingleAsync();
            await db.LeadAssignments.Where(a => a.Id == contacted.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(a => a.FirstContactedAt, created.AddMinutes(30)));
            return 0;
        });

        var m = await MetricsAsync();
        var o = m.GetProperty("overall");
        Assert.Equal(2, o.GetProperty("leads").GetInt32());
        Assert.Equal(1, o.GetProperty("contacted").GetInt32());
        Assert.Equal(2, m.GetProperty("byKind").GetArrayLength());
        var avg = o.GetProperty("avgFirstContactMinutes").GetDouble();
        Assert.InRange(avg, 29.9, 30.1);
    }

    [Fact]
    public async Task AreaWithNoOffice_ShowsAsUnmetDemand()
    {
        var districtB = await Factory.InScopeAsync(s => s.GetRequiredService<HudhudNestApi.Infrastructure.Persistence.AppDbContext>().Districts.Where(d => d.GovernorateId == GovB).Select(d => d.Id).FirstAsync());
        await NewLeadAsync(gov: GovB, district: districtB);
        var m = await MetricsAsync();
        var gap = m.GetProperty("noOfficeDemand").EnumerateArray().Single();
        Assert.Equal(GovB, gap.GetProperty("governorateId").GetInt32());
        Assert.Equal(1, gap.GetProperty("leads").GetInt32());
    }

    [Fact]
    public async Task Metrics_CarryNoPersonalData_AndDaysAreClamped()
    {
        await NewLeadAsync();
        var response = await Admin.GetAsync("/api/admin/leads/metrics?days=100000");
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(365, JsonDocument.Parse(text).RootElement.GetProperty("days").GetInt32());
        Assert.DoesNotContain("Test Visitor", text, StringComparison.Ordinal);
        Assert.DoesNotContain("phone", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("email", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("referenceCode", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }
}
