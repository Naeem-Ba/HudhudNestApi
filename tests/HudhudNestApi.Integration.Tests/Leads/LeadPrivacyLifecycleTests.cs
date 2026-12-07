using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Domain.Compliance.Entities;
using HudhudNestApi.Domain.Leads;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Infrastructure.Compliance;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.Leads;

/// <summary>
/// The privacy side of public requests, over real HTTP and PostgreSQL: the consent evidence that is kept, what the audit trail
/// may and may not hold, the notice an administrator gets when no office fits, withdrawing the optional marketing consent, and
/// the retention job that removes personal data (and only that) when the approved period ends.
/// </summary>
public sealed class LeadConsentAndAdminNoticeTests : LeadTestBase
{
    [Fact]
    public async Task Submit_StoresTheConsentEvidence_AndNothingPersonalReachesTheAuditTrail()
    {
        await MakeOfficeAsync("a", GovA);
        var phone = NewPhone();

        var reference = await SubmitAsync(Lead(NewKey(), phone, "Buy", GovA,
            extra: new { PolicyVersion = "2026-12-07", MarketingConsent = true, Email = "visitor@example.com" }));

        var lead = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PublicLeads.AsNoTracking()
            .SingleAsync(l => l.ReferenceCode == reference));
        Assert.Equal("2026-12-07", lead.PrivacyPolicyVersion);
        Assert.True(lead.MarketingConsent);
        Assert.NotNull(lead.MarketingConsentAt);
        Assert.Null(lead.MarketingConsentWithdrawnAt);
        Assert.Null(lead.PersonalDataErasedAt);

        var audit = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().AuditLogs.AsNoTracking()
            .Where(a => a.Action == "LeadSubmitted").ToListAsync());
        Assert.NotEmpty(audit);
        Assert.All(audit, a =>
        {
            Assert.Null(a.IpAddress);
            var text = (a.OldValue ?? "") + (a.NewValue ?? "");
            Assert.DoesNotContain(phone, text);
            Assert.DoesNotContain("Test Visitor", text);
            Assert.DoesNotContain("visitor@example.com", text);
        });
    }

    [Fact]
    public async Task ABadPolicyVersion_IsRefused_AndAMissingOneIsAccepted()
    {
        await MakeOfficeAsync("a", GovA);

        var bad = await Anonymous.PostAsJsonAsync("/api/public-leads",
            Lead(NewKey(), NewPhone(), "Buy", GovA, extra: new { PolicyVersion = "<script>" }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.StatusCode);
        Assert.Contains("POLICY_VERSION_INVALID", await bad.Content.ReadAsStringAsync());

        // An old client that does not send a version still works; the lead then records none.
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));
        var lead = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PublicLeads.AsNoTracking()
            .SingleAsync(l => l.ReferenceCode == reference));
        Assert.Null(lead.PrivacyPolicyVersion);
    }

    [Fact]
    public async Task RequestWithoutAnyOffice_TellsEveryAdminOnce_WithoutPersonalData()
    {
        var phone = NewPhone();
        var key = NewKey();

        var reference = await SubmitAsync(Lead(key, phone, "Buy", GovB));
        var leadId = await LeadIdAsync(reference);

        // The same form again (a retry) and the same person again (a duplicate) never raise a second notice.
        await SubmitAsync(Lead(key, phone, "Buy", GovB), HttpStatusCode.OK);
        await SubmitAsync(Lead(NewKey(), phone, "Buy", GovB), HttpStatusCode.OK);

        var notices = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().Notifications.AsNoTracking()
            .Where(n => n.Type == NotificationType.LeadUnassigned).ToListAsync());
        var forAdmin = Assert.Single(notices, n => n.RecipientId == AdminUser.Id);
        Assert.Equal(leadId, forAdmin.RelatedEntityId);
        Assert.Contains(reference, forAdmin.Message);
        Assert.DoesNotContain(phone, forAdmin.Message);
        Assert.DoesNotContain("Test Visitor", forAdmin.Message);

        // A request that DID find an office raises no such notice.
        await MakeOfficeAsync("late", GovA);
        await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));
        Assert.Equal(notices.Count, await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().Notifications
            .CountAsync(n => n.Type == NotificationType.LeadUnassigned)));

        // And the admin list names it, so it cannot be forgotten.
        var list = await Json(await Admin.GetAsync("/api/admin/leads?status=NoEligibleOffice"));
        Assert.Equal(1, list.GetProperty("totalCount").GetInt32());
        var stats = await Json(await Admin.GetAsync("/api/admin/leads/stats?days=30"));
        Assert.Equal(1, stats.GetProperty("noEligibleOffice").GetInt32());
    }

    [Fact]
    public async Task WithdrawingMarketingConsent_KeepsTheRequest_AndOnlyAdminsCan()
    {
        var office = await MakeOfficeAsync("a", GovA);
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, extra: new { MarketingConsent = true }));
        var leadId = await LeadIdAsync(reference);

        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.PostAsync($"/api/admin/leads/{leadId}/withdraw-marketing", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As(office.Owner).PostAsync($"/api/admin/leads/{leadId}/withdraw-marketing", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Admin.PostAsync($"/api/admin/leads/{Guid.NewGuid()}/withdraw-marketing", null)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await Admin.PostAsync($"/api/admin/leads/{leadId}/withdraw-marketing", null)).StatusCode);
        // A second call is harmless.
        Assert.Equal(HttpStatusCode.NoContent, (await Admin.PostAsync($"/api/admin/leads/{leadId}/withdraw-marketing", null)).StatusCode);

        var lead = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PublicLeads.AsNoTracking().SingleAsync(l => l.Id == leadId));
        Assert.False(lead.MarketingConsent);
        Assert.NotNull(lead.MarketingConsentWithdrawnAt);
        Assert.NotNull(lead.MarketingConsentAt); // the evidence that it was given stays
        Assert.Equal(LeadStatus.Distributed, lead.Status); // the customer's request is untouched
        Assert.Contains(office.AgencyId, await AssignedAgenciesAsync(reference));

        var audit = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().AuditLogs.AsNoTracking()
            .CountAsync(a => a.Action == "LeadMarketingConsentWithdrawn"));
        Assert.Equal(1, audit); // only the first call changed something
    }

    [Fact]
    public async Task WithoutApprovedPeriods_NothingIsErased()
    {
        // This host has no retention keys (the default until the owner approves the periods): it must never erase.
        await MakeOfficeAsync("a", GovA);
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));

        await using var scope = Factory.Services.CreateAsyncScope();
        var sweep = new ComplianceRetentionHostedService(
            scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>(),
            scope.ServiceProvider.GetRequiredService<IConfiguration>(),
            scope.ServiceProvider.GetRequiredService<ILogger<ComplianceRetentionHostedService>>());
        var result = await sweep.RunOnceAsync(CancellationToken.None, DateTime.UtcNow.AddDays(5000));

        Assert.Equal(0, result.ErasedPublicLeads);
        var lead = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PublicLeads.AsNoTracking()
            .SingleAsync(l => l.ReferenceCode == reference));
        Assert.Null(lead.PersonalDataErasedAt);
        Assert.Equal("Test Visitor", lead.FullName);
    }
}

/// <summary>
/// The retention job for public requests. Both periods are switched on here (they are off by default until the owner approves
/// them), and "now" is moved forward instead of ageing rows, so the cut-off logic itself is what is tested.
/// </summary>
public sealed class LeadRetentionTests : LeadTestBase
{
    public LeadRetentionTests() : base(new Dictionary<string, string?>
    {
        ["DataRetention:PublicLeadClosedDays"] = "90",
        ["DataRetention:PublicLeadMaxDays"] = "365",
    })
    {
    }

    private async Task<ComplianceRetentionHostedService.SweepResult> SweepAsync(DateTime now)
    {
        await using var scope = Factory.Services.CreateAsyncScope();
        var sweep = new ComplianceRetentionHostedService(
            scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>(),
            scope.ServiceProvider.GetRequiredService<IConfiguration>(),
            scope.ServiceProvider.GetRequiredService<ILogger<ComplianceRetentionHostedService>>());
        return await sweep.RunOnceAsync(CancellationToken.None, now);
    }

    private async Task<Guid> AssignmentOfAsync(string reference, Guid agencyId)
        => await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments.AsNoTracking()
            .Where(a => a.AgencyId == agencyId
                        && a.LeadId == s.GetRequiredService<AppDbContext>().PublicLeads.Where(l => l.ReferenceCode == reference).Select(l => l.Id).First())
            .Select(a => a.Id).SingleAsync());

    private Task<PublicLead> LeadAsync(string reference)
        => Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PublicLeads.AsNoTracking().SingleAsync(l => l.ReferenceCode == reference));

    [Fact]
    public async Task OnlyExpiredRequests_AreAnonymised_ActiveOnesWaitForTheHardLimit_AndARerunChangesNothing()
    {
        var office = await MakeOfficeAsync("a", GovA);
        var realNow = DateTime.UtcNow;

        // closed: the office finished it. active: the office is still working on it. fresh: closed too, but changed recently.
        var closed = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, extra: new { Email = "x@example.com", MarketingConsent = true }));
        var active = await SubmitAsync(Lead(NewKey(), NewPhone(), "Rent", GovA));
        var noOffice = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovB));

        var closedAssignment = await AssignmentOfAsync(closed, office.AgencyId);
        await As(office.Owner).PostAsJsonAsync($"/api/office-leads/{closedAssignment}/notes", new { text = "Called Test Visitor on their number", outcome = "Reached" });
        Assert.Equal(HttpStatusCode.OK, (await As(office.Owner).PostAsJsonAsync($"/api/office-leads/{closedAssignment}/status", new { status = "Completed" })).StatusCode);
        var activeAssignment = await AssignmentOfAsync(active, office.AgencyId);
        Assert.Equal(HttpStatusCode.OK, (await As(office.Owner).PostAsJsonAsync($"/api/office-leads/{activeAssignment}/status", new { status = "InProgress" })).StatusCode);

        // 30 days later nothing has expired.
        Assert.Equal(0, (await SweepAsync(realNow.AddDays(30))).ErasedPublicLeads);
        Assert.Null((await LeadAsync(closed)).PersonalDataErasedAt);

        // 100 days later: only the closed request is past its 90 days. The active one and the one nobody took stay intact.
        Assert.Equal(1, (await SweepAsync(realNow.AddDays(100))).ErasedPublicLeads);
        var erased = await LeadAsync(closed);
        Assert.NotNull(erased.PersonalDataErasedAt);
        Assert.Equal(PublicLead.ErasedName, erased.FullName);
        Assert.Equal(PublicLead.ErasedPhone, erased.PhoneE164);
        Assert.Null(erased.Email);
        Assert.Null(erased.Details);
        Assert.Equal(string.Empty, erased.ClientKeyHash);
        Assert.False(erased.MarketingConsent);
        // What statistics need is still there.
        Assert.Equal(LeadKind.Buy, erased.Kind);
        Assert.Equal(GovA, erased.GovernorateId);
        Assert.Equal(LeadStatus.Distributed, erased.Status);
        Assert.Equal(1, erased.DistributionRounds);
        Assert.True(erased.PrivacyConsentAt > DateTime.MinValue);

        var stillActive = await LeadAsync(active);
        Assert.Null(stillActive.PersonalDataErasedAt);
        Assert.Equal("Test Visitor", stillActive.FullName);
        Assert.Null((await LeadAsync(noOffice)).PersonalDataErasedAt);

        // The office's note on the erased request lost its text (it named the customer); the history of what happened stays.
        var notes = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignmentNotes.AsNoTracking()
            .Where(n => n.AssignmentId == closedAssignment).ToListAsync());
        Assert.All(notes, n => Assert.Equal(string.Empty, n.Text));
        Assert.NotEmpty(await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadStatusEvents.AsNoTracking()
            .Where(e => e.AssignmentId == closedAssignment).ToListAsync()));

        // Running the job again (a restart, a second instance) changes nothing.
        Assert.Equal(0, (await SweepAsync(realNow.AddDays(100))).ErasedPublicLeads);

        // After the hard limit every request goes, handled or not.
        Assert.Equal(2, (await SweepAsync(realNow.AddDays(400))).ErasedPublicLeads);
        Assert.NotNull((await LeadAsync(active)).PersonalDataErasedAt);
        Assert.NotNull((await LeadAsync(noOffice)).PersonalDataErasedAt);
        Assert.Equal(0, (await SweepAsync(realNow.AddDays(400))).ErasedPublicLeads);

        // Nothing was deleted: the counts are the same.
        Assert.Equal(3, await LeadCountAsync());
        Assert.Equal(2, await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments.CountAsync()));

        // The audit trail says how many, never whose.
        var audit = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().AuditLogs.AsNoTracking()
            .Where(a => a.Action == "LeadPersonalDataErased").ToListAsync());
        Assert.Equal(2, audit.Count);
        Assert.All(audit, a =>
        {
            Assert.Null(a.IpAddress);
            Assert.DoesNotContain("Test Visitor", a.NewValue ?? "");
            Assert.DoesNotContain("x@example.com", a.NewValue ?? "");
        });
    }

    [Fact]
    public async Task ErasedRequest_ShowsAsErased_IsNotCountedAsUnhandled_AndCannotBeRedistributed()
    {
        var office = await MakeOfficeAsync("a", GovA);
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));
        var leadId = await LeadIdAsync(reference);
        var assignment = await AssignmentOfAsync(reference, office.AgencyId);

        await SweepAsync(DateTime.UtcNow.AddDays(400));

        var detail = await Json(await Admin.GetAsync($"/api/admin/leads/{leadId}"));
        Assert.True(detail.GetProperty("personalDataErased").GetBoolean());
        Assert.Equal(PublicLead.ErasedName, detail.GetProperty("customerName").GetString());
        var officeDetail = await Json(await As(office.Owner).GetAsync($"/api/office-leads/{assignment}"));
        Assert.True(officeDetail.GetProperty("personalDataErased").GetBoolean());

        // Nobody can be contacted any more, so it is no longer "waiting for a first contact".
        var stats = await Json(await Admin.GetAsync("/api/admin/leads/stats?days=30"));
        Assert.Equal(0, stats.GetProperty("unhandled").GetInt32());

        var redistribute = await Admin.PostAsJsonAsync($"/api/admin/leads/{leadId}/redistribute", new { extraCount = 3 });
        Assert.Equal(HttpStatusCode.Conflict, redistribute.StatusCode);
        Assert.Contains("LEAD_DATA_ERASED", await redistribute.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AccountUnderLegalHold_IsNeverAnonymised()
    {
        await MakeOfficeAsync("a", GovA);
        var visitor = await Factory.SeedUserAsync("held-visitor");
        await Json(await As(visitor).PostAsJsonAsync("/api/public-leads", Lead(NewKey(), NewPhone(), "Buy", GovA)), HttpStatusCode.Created);
        await Factory.InScopeAsync(async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            db.LegalHolds.Add(LegalHold.Place(visitor.Id, "dispute", AdminUser.Id, DateTime.UtcNow));
            await db.SaveChangesAsync();
        });

        Assert.Equal(0, (await SweepAsync(DateTime.UtcNow.AddDays(800))).ErasedPublicLeads);
        var lead = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PublicLeads.AsNoTracking().SingleAsync());
        Assert.Null(lead.PersonalDataErasedAt);
        Assert.Equal("Test Visitor", lead.FullName);
    }
}
