using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Investments.Enums;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.Investments;

/// <summary>
/// Audit 2026-12-01, decisions D-02 (the offering party is an office, verified by an administrator) and D-03
/// (separation of duties). Real HTTP, real Postgres rows: the gates are proven in the running API, not only in the
/// handlers.
/// </summary>
[Trait("Feature", "Investments")]
[Trait("Category", "OfferingParty")]
public sealed class InvestmentOfferingPartyTests : IClassFixture<InvestmentApiTestFactory>, IAsyncLifetime
{
    private const string Admin = "/api/admin/investments/projects";
    private const string Public = "/api/investments/projects";

    private readonly InvestmentApiTestFactory _factory;

    public InvestmentOfferingPartyTests(InvestmentApiTestFactory factory) => _factory = factory;

    public Task InitializeAsync() => _factory.PrepareDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private sealed record Setup(SeededUser Creator, SeededUser Reviewer, Guid PropertyId, Guid AgencyId, Guid ProjectId);

    /// <summary>A ready project (financials, risk, documents) created by <c>Creator</c>, waiting for a reviewer.</summary>
    private async Task<Setup> SeedUnderReviewAsync(
        bool officeVerified = true, bool officeActive = true, bool ownershipVerified = false, bool withOffice = true)
    {
        var creator = await _factory.SeedUserAsync("creator", RoleNames.Admin);
        var reviewer = await _factory.SeedUserAsync("reviewer", RoleNames.Admin);
        var propertyId = await _factory.SeedStrangersPropertyAsync();
        var agencyId = await _factory.SeedOfferingAgencyAsync((await _factory.SeedUserAsync("officeowner", RoleNames.AgencyOwner)).Id, officeVerified, officeActive);
        var projectId = await _factory.SeedInvestmentProjectAsync(
            propertyId, creator.Id, InvestmentProjectStatus.UnderReview,
            offeringAgencyId: withOffice ? agencyId : null,
            ownershipVerifiedBy: ownershipVerified ? reviewer.Id : null);
        await _factory.SeedFinancialsAsync(projectId);
        await _factory.SeedRiskAsync(projectId);
        await _factory.SeedDocumentAsync(projectId, isPublic: true, InvestmentDocumentType.ProjectPlan);
        await _factory.SeedDocumentAsync(projectId, isPublic: true, InvestmentDocumentType.FinancialStatement);
        await _factory.SeedDocumentAsync(projectId, isPublic: false, InvestmentDocumentType.OwnershipDocument);
        return new Setup(creator, reviewer, propertyId, agencyId, projectId);
    }

    private HttpClient As(SeededUser user) => _factory.AuthedClient(user.AccessToken);

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private Task<string> StatusOfAsync(Guid projectId) => _factory.InScopeAsync(async s =>
        (await s.GetRequiredService<AppDbContext>().InvestmentProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).Status.ToString());

    private Task SetOfficeAsync(Guid agencyId, Guid byUserId, AgencyVerificationStatus status) => _factory.InScopeAsync(async s =>
    {
        var db = s.GetRequiredService<AppDbContext>();
        var agency = await db.Agencies.SingleAsync(a => a.Id == agencyId);
        db.AgencyVerificationEvents.Add(agency.SetVerification(status, byUserId, "integration test", DateTime.UtcNow));
        await db.SaveChangesAsync();
    });

    // ── Create ────────────────────────────────────────────────────────

    [Fact(DisplayName = "Create: a new project must name its offering office (422 without)")]
    public async Task Create_WithoutOffice_Returns422()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var propertyId = await _factory.SeedPropertyAsync(admin.Id);

        var response = await As(admin).PostAsJsonAsync(Admin,
            new { propertyId, title = "T", description = "D", projectType = "Residential", currency = "USD" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact(DisplayName = "Create: an office that does not exist is refused and nothing is created")]
    public async Task Create_UnknownOffice_IsRefused()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var propertyId = await _factory.SeedPropertyAsync(admin.Id);

        var response = await As(admin).PostAsJsonAsync(Admin, new
        {
            propertyId,
            title = "T",
            description = "D",
            projectType = "Residential",
            currency = "USD",
            offeringAgencyId = Guid.NewGuid(),
        });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, await _factory.InScopeAsync(async s => await s.GetRequiredService<AppDbContext>().InvestmentProjects.CountAsync()));
    }

    [Fact(DisplayName = "Create: a deactivated office cannot offer a new project")]
    public async Task Create_InactiveOffice_Returns409()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var propertyId = await _factory.SeedPropertyAsync(admin.Id);
        var agencyId = await _factory.SeedOfferingAgencyAsync(admin.Id, verified: true, active: false);

        var response = await As(admin).PostAsJsonAsync(Admin, new
        {
            propertyId,
            title = "T",
            description = "D",
            projectType = "Residential",
            currency = "USD",
            offeringAgencyId = agencyId,
        });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    // ── Approval gate ─────────────────────────────────────────────────

    [Fact(DisplayName = "Approve: refused (409) while the project's ownership is not verified")]
    public async Task Approve_WithoutOwnershipVerification_Returns409()
    {
        var s = await SeedUnderReviewAsync(ownershipVerified: false);

        var response = await As(s.Reviewer).PostAsync($"{Admin}/{s.ProjectId}/approve", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("UnderReview", await StatusOfAsync(s.ProjectId));
    }

    [Fact(DisplayName = "Approve: refused (409) when the office is not verified by an administrator")]
    public async Task Approve_UnverifiedOffice_Returns409()
    {
        var s = await SeedUnderReviewAsync(officeVerified: false, ownershipVerified: true);

        var response = await As(s.Reviewer).PostAsync($"{Admin}/{s.ProjectId}/approve", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("UnderReview", await StatusOfAsync(s.ProjectId));
    }

    [Fact(DisplayName = "Approve: refused (409) when the office is deactivated")]
    public async Task Approve_InactiveOffice_Returns409()
    {
        var s = await SeedUnderReviewAsync(officeActive: false, ownershipVerified: true);

        var response = await As(s.Reviewer).PostAsync($"{Admin}/{s.ProjectId}/approve", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact(DisplayName = "Approve: refused (409) for a project with no offering office (a legacy project must be assigned one first)")]
    public async Task Approve_NoOffice_Returns409()
    {
        var s = await SeedUnderReviewAsync(withOffice: false);

        var response = await As(s.Reviewer).PostAsync($"{Admin}/{s.ProjectId}/approve", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact(DisplayName = "Approve: succeeds for a different administrator once office and ownership are verified")]
    public async Task Approve_AllGatesPassed_Succeeds()
    {
        var s = await SeedUnderReviewAsync(ownershipVerified: true);

        var response = await As(s.Reviewer).PostAsync($"{Admin}/{s.ProjectId}/approve", null);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("Approved", await StatusOfAsync(s.ProjectId));
    }

    // ── Separation of duties (D-03) ───────────────────────────────────

    [Fact(DisplayName = "D-03: the administrator who created a project cannot approve it (403 with the separation code)")]
    public async Task Creator_CannotApprove()
    {
        var s = await SeedUnderReviewAsync(ownershipVerified: true);

        var response = await As(s.Creator).PostAsync($"{Admin}/{s.ProjectId}/approve", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("INVESTMENT_SEPARATION_OF_DUTIES", await response.Content.ReadAsStringAsync());
        Assert.Equal("UnderReview", await StatusOfAsync(s.ProjectId));
    }

    [Fact(DisplayName = "D-03: the creator cannot verify the ownership of their own project")]
    public async Task Creator_CannotVerifyOwnership()
    {
        var s = await SeedUnderReviewAsync();

        var response = await As(s.Creator).PostAsJsonAsync($"{Admin}/{s.ProjectId}/verify-ownership", new { note = "x" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var verified = await _factory.InScopeAsync(async x =>
            (await x.GetRequiredService<AppDbContext>().InvestmentProjects.AsNoTracking().SingleAsync(p => p.Id == s.ProjectId)).OwnershipVerifiedAt);
        Assert.Null(verified);
    }

    [Fact(DisplayName = "D-03: the creator cannot schedule or publish their own approved project")]
    public async Task Creator_CannotScheduleOrPublish()
    {
        var s = await SeedUnderReviewAsync(ownershipVerified: true);
        Assert.Equal(HttpStatusCode.NoContent, (await As(s.Reviewer).PostAsync($"{Admin}/{s.ProjectId}/approve", null)).StatusCode);

        var schedule = await As(s.Creator).PostAsJsonAsync($"{Admin}/{s.ProjectId}/schedule", new { scheduledPublishAt = (DateTime?)null });
        Assert.Equal(HttpStatusCode.Forbidden, schedule.StatusCode);

        Assert.Equal(HttpStatusCode.NoContent,
            (await As(s.Reviewer).PostAsJsonAsync($"{Admin}/{s.ProjectId}/schedule", new { scheduledPublishAt = (DateTime?)null })).StatusCode);
        var publish = await As(s.Creator).PostAsync($"{Admin}/{s.ProjectId}/publish", null);
        Assert.Equal(HttpStatusCode.Forbidden, publish.StatusCode);
        Assert.Equal("Scheduled", await StatusOfAsync(s.ProjectId));
    }

    [Fact(DisplayName = "D-03: one reviewing administrator may verify ownership and approve (a lone admin works when an office created the project)")]
    public async Task SameReviewer_CanVerifyAndApprove()
    {
        var s = await SeedUnderReviewAsync();
        var client = As(s.Reviewer);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsJsonAsync($"{Admin}/{s.ProjectId}/verify-ownership", new { note = "سند الملكية مطابق" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"{Admin}/{s.ProjectId}/approve", null)).StatusCode);
    }

    // ── Ownership verification ────────────────────────────────────────

    [Fact(DisplayName = "Verify ownership: recorded with who, when and the note, and written to the audit log")]
    public async Task VerifyOwnership_IsRecordedAndAudited()
    {
        var s = await SeedUnderReviewAsync();

        Assert.Equal(HttpStatusCode.NoContent,
            (await As(s.Reviewer).PostAsJsonAsync($"{Admin}/{s.ProjectId}/verify-ownership", new { note = "  سند طابو رقم 5  " })).StatusCode);

        await _factory.InScopeAsync(async x =>
        {
            var db = x.GetRequiredService<AppDbContext>();
            var project = await db.InvestmentProjects.AsNoTracking().SingleAsync(p => p.Id == s.ProjectId);
            Assert.NotNull(project.OwnershipVerifiedAt);
            Assert.Equal(s.Reviewer.Id, project.OwnershipVerifiedByUserId);
            Assert.Equal("سند طابو رقم 5", project.OwnershipVerificationNote);

            var audit = await db.AuditLogs.AsNoTracking()
                .Where(a => a.Action == AuditActions.InvestmentOwnershipVerifiedByAdmin).ToListAsync();
            var row = Assert.Single(audit);
            Assert.Equal(s.Reviewer.Id, row.UserId);
        });
    }

    [Theory(DisplayName = "Verify ownership: only a project under review can be verified (409/400 otherwise)")]
    [InlineData(InvestmentProjectStatus.Draft)]
    [InlineData(InvestmentProjectStatus.Approved)]
    [InlineData(InvestmentProjectStatus.Published)]
    public async Task VerifyOwnership_WrongStatus_IsRefused(InvestmentProjectStatus status)
    {
        var creator = await _factory.SeedUserAsync("creator", RoleNames.Admin);
        var reviewer = await _factory.SeedUserAsync("reviewer", RoleNames.Admin);
        var propertyId = await _factory.SeedPropertyAsync(creator.Id);
        var agencyId = await _factory.SeedOfferingAgencyAsync(creator.Id);
        var projectId = await _factory.SeedInvestmentProjectAsync(propertyId, creator.Id, status, offeringAgencyId: agencyId);

        var response = await As(reviewer).PostAsJsonAsync($"{Admin}/{projectId}/verify-ownership", new { note = "x" });

        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict, $"got {response.StatusCode}");
    }

    [Fact(DisplayName = "Verify ownership: a non-admin is refused (403) and an anonymous caller gets 401")]
    public async Task VerifyOwnership_RequiresAdmin()
    {
        var s = await SeedUnderReviewAsync();
        var agent = await _factory.SeedUserAsync("agencyowner", RoleNames.AgencyOwner);

        Assert.Equal(HttpStatusCode.Forbidden,
            (await As(agent).PostAsJsonAsync($"{Admin}/{s.ProjectId}/verify-ownership", new { note = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _factory.AuthedClient().PostAsJsonAsync($"{Admin}/{s.ProjectId}/verify-ownership", new { note = "x" })).StatusCode);
    }

    [Fact(DisplayName = "Returning a project to the office and sending it again clears the earlier ownership verification")]
    public async Task Resubmission_ClearsOwnershipVerification()
    {
        var s = await SeedUnderReviewAsync(ownershipVerified: true);
        Assert.Equal(HttpStatusCode.NoContent,
            (await As(s.Reviewer).PostAsJsonAsync($"{Admin}/{s.ProjectId}/reject", new { reason = "المستند غير واضح" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await As(s.Creator).PostAsync($"{Admin}/{s.ProjectId}/submit-review", null)).StatusCode);

        var response = await As(s.Reviewer).PostAsync($"{Admin}/{s.ProjectId}/approve", null);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    // ── Changing the office ───────────────────────────────────────────

    [Fact(DisplayName = "Assign office: allowed on a draft, changing the office clears the ownership verification")]
    public async Task AssignOffice_OnDraft_Works()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var propertyId = await _factory.SeedStrangersPropertyAsync();
        var otherOwner = await _factory.SeedUserAsync("agencyowner", RoleNames.AgencyOwner);
        var first = await _factory.SeedOfferingAgencyAsync((await _factory.SeedUserAsync("officeowner", RoleNames.AgencyOwner)).Id);
        var second = await _factory.SeedOfferingAgencyAsync(otherOwner.Id);
        var projectId = await _factory.SeedInvestmentProjectAsync(propertyId, admin.Id, InvestmentProjectStatus.Draft, offeringAgencyId: first);

        var response = await As(admin).PutAsJsonAsync($"{Admin}/{projectId}/offering-agency", new { agencyId = second });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var offering = (await JsonAsync(await As(admin).GetAsync($"{Admin}/{projectId}"))).GetProperty("offering");
        Assert.Equal(second, offering.GetProperty("agencyId").GetGuid());
        Assert.False(offering.GetProperty("ownershipVerified").GetBoolean());
    }

    [Fact(DisplayName = "Assign office: refused once the project is under review or later")]
    public async Task AssignOffice_AfterSubmission_IsRefused()
    {
        var s = await SeedUnderReviewAsync();
        var otherOwner = await _factory.SeedUserAsync("agencyowner", RoleNames.AgencyOwner);
        var other = await _factory.SeedOfferingAgencyAsync(otherOwner.Id);

        var response = await As(s.Creator).PutAsJsonAsync($"{Admin}/{s.ProjectId}/offering-agency", new { agencyId = other });

        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict, $"got {response.StatusCode}");
    }

    // ── Office revoked after approval ─────────────────────────────────

    [Fact(DisplayName = "Publish: refused (409) when the office lost its verification after the project was approved")]
    public async Task Publish_AfterOfficeRevoked_Returns409()
    {
        var s = await SeedUnderReviewAsync(ownershipVerified: true);
        var client = As(s.Reviewer);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"{Admin}/{s.ProjectId}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PostAsJsonAsync($"{Admin}/{s.ProjectId}/schedule", new { scheduledPublishAt = (DateTime?)null })).StatusCode);

        await SetOfficeAsync(s.AgencyId, s.Reviewer.Id, AgencyVerificationStatus.Revoked);

        var response = await client.PostAsync($"{Admin}/{s.ProjectId}/publish", null);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("Scheduled", await StatusOfAsync(s.ProjectId));
    }

    [Fact(DisplayName = "Schedule: refused (409) when the office lost its verification after approval")]
    public async Task Schedule_AfterOfficeRevoked_Returns409()
    {
        var s = await SeedUnderReviewAsync(ownershipVerified: true);
        var client = As(s.Reviewer);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"{Admin}/{s.ProjectId}/approve", null)).StatusCode);

        await SetOfficeAsync(s.AgencyId, s.Reviewer.Id, AgencyVerificationStatus.Revoked);

        var response = await client.PostAsJsonAsync($"{Admin}/{s.ProjectId}/schedule", new { scheduledPublishAt = (DateTime?)null });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    // ── Exposure ──────────────────────────────────────────────────────

    [Fact(DisplayName = "Public details name the offering office, its slug and verified flag, and leak no internal ids or review data")]
    public async Task PublicDetails_ExposeOfferingParty_WithoutInternals()
    {
        var creator = await _factory.SeedUserAsync("creator", RoleNames.Admin);
        var reviewer = await _factory.SeedUserAsync("reviewer", RoleNames.Admin);
        var propertyId = await _factory.SeedPropertyAsync(creator.Id);
        var agencyId = await _factory.SeedOfferingAgencyAsync(creator.Id);
        var projectId = await _factory.SeedInvestmentProjectAsync(
            propertyId, creator.Id, InvestmentProjectStatus.Published, offeringAgencyId: agencyId, ownershipVerifiedBy: reviewer.Id);

        var response = await _factory.AuthedClient().GetAsync($"{Public}/{projectId}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var party = JsonDocument.Parse(body).RootElement.GetProperty("offeringParty");
        Assert.Equal(agencyId, party.GetProperty("agencyId").GetGuid());
        Assert.StartsWith("office-", party.GetProperty("slug").GetString());
        Assert.True(party.GetProperty("isVerified").GetBoolean());
        Assert.DoesNotContain(reviewer.Id.ToString(), body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ownershipVerif", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("contactEmail", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact(DisplayName = "Admin review shows the office, its verification state and the ownership record; the list shows the office column")]
    public async Task AdminViews_ShowOfficeAndVerification()
    {
        var s = await SeedUnderReviewAsync(ownershipVerified: true);

        var review = await JsonAsync(await As(s.Reviewer).GetAsync($"{Admin}/{s.ProjectId}"));
        var offering = review.GetProperty("offering");
        Assert.Equal(s.AgencyId, offering.GetProperty("agencyId").GetGuid());
        Assert.Equal("Verified", offering.GetProperty("verificationStatus").GetString());
        Assert.True(offering.GetProperty("ownershipVerified").GetBoolean());
        Assert.Equal(s.Reviewer.Id, offering.GetProperty("ownershipVerifiedByUserId").GetGuid());
        Assert.Equal(s.Creator.Id, offering.GetProperty("creatorUserId").GetGuid());

        var list = await JsonAsync(await As(s.Reviewer).GetAsync(Admin));
        var row = list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetGuid() == s.ProjectId);
        Assert.Equal(s.AgencyId, row.GetProperty("offeringAgencyId").GetGuid());
        Assert.True(row.GetProperty("isOwnershipVerified").GetBoolean());
    }
}
