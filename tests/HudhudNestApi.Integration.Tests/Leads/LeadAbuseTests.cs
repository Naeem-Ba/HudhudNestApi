using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.Leads;

/// <summary>
/// Work package 9: attacks against the request lifecycle, written as the attack and not as the feature: broken access control on
/// every new admin route, office-to-office access, mass assignment, stored script, SQL text in filters, cookie-only (CSRF-style)
/// calls, a foreign origin, and a forged forwarding header against the per-client cap.
/// </summary>
public sealed class LeadAbuseTests : LeadTestBase
{
    public LeadAbuseTests() : base(new Dictionary<string, string?>
    {
        ["Leads:MaxPerClientHour"] = "3",
        ["Leads:ChallengeAfterPerClientHour"] = "1000",
        ["Leads:MaxOfficesPerLead"] = "2",
        ["Leads:EscalationJobEnabled"] = "false",
    })
    {
    }

    private Office _a = null!, _b = null!;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _a = await MakeOfficeAsync("a", GovA, DistrictA1);
        _b = await MakeOfficeAsync("b", GovA, DistrictA1);
    }

    private async Task<Guid> AssignmentOf(Office office)
        => (await Json(await As(office.Owner).GetAsync("/api/office-leads?pageSize=10"))).GetProperty("items")[0].GetProperty("assignmentId").GetGuid();

    // ── Broken access control ────────────────────────────────────────────────

    [Fact]
    public async Task EveryAdminLeadRoute_RefusesAnonymous_AndAnOfficeOwner()
    {
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));
        var id = await LeadIdAsync(reference);
        var routes = new (HttpMethod Method, string Url, object? Body)[]
        {
            (HttpMethod.Get, "/api/admin/leads", null),
            (HttpMethod.Get, "/api/admin/leads/stats", null),
            (HttpMethod.Get, "/api/admin/leads/metrics", null),
            (HttpMethod.Get, "/api/admin/leads/channels", null),
            (HttpMethod.Get, "/api/admin/leads/offices", null),
            (HttpMethod.Get, $"/api/admin/leads/{id}", null),
            (HttpMethod.Post, $"/api/admin/leads/{id}/close", new { reason = "ten chars at least" }),
            (HttpMethod.Post, $"/api/admin/leads/{id}/reopen", new { reason = "ten chars at least" }),
            (HttpMethod.Post, $"/api/admin/leads/{id}/redistribute", new { }),
            (HttpMethod.Post, $"/api/admin/leads/{id}/withdraw-marketing", null),
        };

        foreach (var (method, url, body) in routes)
        {
            using var anon = new HttpRequestMessage(method, url);
            if (body is not null) anon.Content = JsonContent.Create(body);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.SendAsync(anon)).StatusCode);

            using var office = new HttpRequestMessage(method, url);
            if (body is not null) office.Content = JsonContent.Create(body);
            Assert.Equal(HttpStatusCode.Forbidden, (await As(_a.Owner).SendAsync(office)).StatusCode);
        }

        // Nothing moved.
        Assert.Equal(2, (await AssignedAgenciesAsync(reference)).Count);
    }

    [Fact]
    public async Task OfficeCannotActOnTheOtherOfficesAssignment_InAnyWay()
    {
        await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));
        var bId = await AssignmentOf(_b);
        var a = As(_a.Owner);

        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync($"/api/office-leads/{bId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.PostAsJsonAsync($"/api/office-leads/{bId}/status", new { status = "Completed" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.PostAsJsonAsync($"/api/office-leads/{bId}/notes", new { text = "mine now" })).StatusCode);

        // B opening its own copy marks it viewed; what matters is that nothing A sent took effect.
        var after = await Json(await As(_b.Owner).GetAsync($"/api/office-leads/{bId}"));
        Assert.Contains(after.GetProperty("status").GetString(), new[] { "New", "Viewed" });
        Assert.DoesNotContain("mine now", after.GetRawText(), StringComparison.Ordinal);
    }

    // ── Mass assignment ──────────────────────────────────────────────────────

    [Fact]
    public async Task OfficeStatusBody_CannotCarryDatesOwnersOrClosure()
    {
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));
        var leadId = await LeadIdAsync(reference);
        var aId = await AssignmentOf(_a);

        var forged = new Dictionary<string, object?>
        {
            ["status"] = "Completed",
            ["viewedAt"] = "2001-01-01T00:00:00Z",
            ["firstContactedAt"] = "2001-01-01T00:00:00Z",
            ["agencyId"] = _b.AgencyId,
            ["leadId"] = Guid.NewGuid(),
            ["closedAt"] = "2001-01-01T00:00:00Z",
            ["closedReason"] = "Customer",
            ["customerOutcome"] = "AgreedWithOffice",
            ["graceEndsAt"] = "2001-01-01T00:00:00Z",
            ["notifiedAt"] = "2001-01-01T00:00:00Z",
        };
        Assert.Equal(HttpStatusCode.OK, (await As(_a.Owner).PostAsJsonAsync($"/api/office-leads/{aId}/status", forged)).StatusCode);

        await Factory.InScopeAsync(async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            var assignment = await db.LeadAssignments.AsNoTracking().SingleAsync(x => x.Id == aId);
            Assert.Equal(_a.AgencyId, assignment.AgencyId);
            Assert.Equal(leadId, assignment.LeadId);
            Assert.True(assignment.ViewedAt is null || assignment.ViewedAt.Value.Year > 2020);
            Assert.True(assignment.FirstContactedAt is null || assignment.FirstContactedAt.Value.Year > 2020);
            var lead = await db.PublicLeads.AsNoTracking().SingleAsync(x => x.Id == leadId);
            Assert.Null(lead.ClosedAt);
            Assert.Null(lead.CustomerOutcome);
            Assert.True(lead.GraceEndsAt is null || lead.GraceEndsAt.Value.Year > 2020);
            return 0;
        });
    }

    [Fact]
    public async Task PublicSubmitBody_CannotSetServerOwnedFields()
    {
        var forged = new Dictionary<string, object?>((Dictionary<string, object?>)Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1))
        {
            ["status"] = "Closed",
            ["userId"] = Guid.NewGuid(),
            ["closedAt"] = "2001-01-01T00:00:00Z",
            ["trackingCodeHash"] = "x",
            ["referenceCode"] = "AAAAAAAA",
            ["escalationRounds"] = 99,
            ["personalDataErasedAt"] = "2001-01-01T00:00:00Z",
        };
        var reference = await SubmitAsync(forged);
        Assert.NotEqual("AAAAAAAA", reference);

        await Factory.InScopeAsync(async s =>
        {
            var lead = await s.GetRequiredService<AppDbContext>().PublicLeads.AsNoTracking().SingleAsync(l => l.ReferenceCode == reference);
            Assert.Null(lead.UserId);
            Assert.Null(lead.ClosedAt);
            Assert.Null(lead.PersonalDataErasedAt);
            Assert.Equal(0, lead.EscalationRounds);
            return 0;
        });
    }

    // ── Injection ────────────────────────────────────────────────────────────

    [Fact]
    public async Task ScriptInDetails_IsReturnedAsJsonText_WithNoSniffing_AndNeverAsMarkup()
    {
        var script = "<img src=x onerror=alert(1)><script>alert(2)</script>";
        await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1, extra: new { Details = script }));
        var aId = await AssignmentOf(_a);

        var response = await As(_a.Owner).GetAsync($"/api/office-leads/{aId}");
        var raw = await response.Content.ReadAsStringAsync();
        Assert.StartsWith("application/json", response.Content.Headers.ContentType?.MediaType ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        // The API does not rewrite the text (its JSON encoder leaves < alone), so the guarantees are the JSON content type, nosniff,
        // and the page showing details as text only; the app test below pins the second half in the page code.
        Assert.True(response.Headers.TryGetValues("X-Content-Type-Options", out var nosniff) && nosniff.Contains("nosniff"));
        // The text itself round-trips unchanged for the page to show as text.
        Assert.Equal(script, JsonDocument.Parse(raw).RootElement.GetProperty("details").GetString());
    }

    [Theory]
    [InlineData("'; DROP TABLE \"PublicLeads\"; --")]
    [InlineData("' OR '1'='1")]
    [InlineData("%' OR 1=1 --")]
    public async Task SqlTextInFilters_IsJustText_AndNothingIsLost(string payload)
    {
        await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));
        var q = Uri.EscapeDataString(payload);

        var admin = await Json(await Admin.GetAsync($"/api/admin/leads?reference={q}"));
        Assert.Equal(0, admin.GetProperty("totalCount").GetInt32());
        var office = await Json(await As(_a.Owner).GetAsync($"/api/office-leads?search={q}"));
        Assert.Equal(0, office.GetProperty("totalCount").GetInt32());
        var offices = await Json(await Admin.GetAsync($"/api/admin/leads/offices?search={q}"));
        Assert.Equal(0, offices.GetProperty("totalCount").GetInt32());

        Assert.Equal(1, await LeadCountAsync());
    }

    // ── Cookie-only calls, foreign origin ────────────────────────────────────

    [Fact]
    public async Task CookieAlone_IsNeverAuthentication()
    {
        await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));
        var aId = await AssignmentOf(_a);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/office-leads/{aId}/status") { Content = JsonContent.Create(new { status = "Completed" }) };
        request.Headers.Add("Cookie", $"access_token={_a.Owner.AccessToken}; token={_a.Owner.AccessToken}; .AspNetCore.Cookies={_a.Owner.AccessToken}");
        request.Headers.Add("Origin", "https://evil.example");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.SendAsync(request)).StatusCode);

        var after = await Json(await As(_a.Owner).GetAsync($"/api/office-leads/{aId}"));
        Assert.Contains(after.GetProperty("status").GetString(), new[] { "New", "Viewed" });
    }

    [Fact]
    public async Task ForeignOrigin_IsNotAllowedByCors()
    {
        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/public-leads/track");
        preflight.Headers.Add("Origin", "https://evil.example");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        var response = await Anonymous.SendAsync(preflight);
        Assert.False(response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    // ── Spoofing ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task ForgedForwardingHeaders_DoNotBuyMoreSubmissions()
    {
        for (var i = 0; i < 3; i++)
        {
            using var ok = new HttpRequestMessage(HttpMethod.Post, "/api/public-leads") { Content = JsonContent.Create(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1)) };
            ok.Headers.Add("X-Forwarded-For", $"203.0.113.{10 + i}");
            Assert.Equal(HttpStatusCode.Created, (await Anonymous.SendAsync(ok)).StatusCode);
        }

        using var fourth = new HttpRequestMessage(HttpMethod.Post, "/api/public-leads") { Content = JsonContent.Create(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1)) };
        fourth.Headers.Add("X-Forwarded-For", "198.51.100.77");
        fourth.Headers.Add("X-Real-IP", "198.51.100.78");
        fourth.Headers.Add("CF-Connecting-IP", "198.51.100.79");
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Anonymous.SendAsync(fourth)).StatusCode);
        Assert.Equal(3, await LeadCountAsync());
    }
}
