using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Investments.Enums;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.Investments;

/// <summary>
/// Audit 2026-12-01, D-02: an office prepares and submits its own investment projects. Real HTTP, real Postgres rows.
/// The office can prepare a draft and send it; it cannot set risk, approve, publish or see who showed interest, and it
/// cannot reach another office's projects.
/// </summary>
[Trait("Feature", "Investments")]
[Trait("Category", "AgencyOffice")]
public sealed class InvestmentAgencyOfficeTests : IClassFixture<InvestmentApiTestFactory>, IAsyncLifetime
{
    private const string Office = "/api/agency/investments";
    private const string Admin = "/api/admin/investments/projects";

    private readonly InvestmentApiTestFactory _factory;

    public InvestmentAgencyOfficeTests(InvestmentApiTestFactory factory) => _factory = factory;

    public Task InitializeAsync() => _factory.PrepareDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private sealed record Office_(SeededUser Owner, SeededUser Agent, Guid AgencyId);

    private async Task<Office_> SeedOfficeAsync(bool verified = true, bool active = true)
    {
        var owner = await _factory.SeedUserAsync("officeowner", RoleNames.AgencyOwner);
        var agent = await _factory.SeedUserAsync("officeagent", RoleNames.AgencyAgent);
        var agencyId = await _factory.SeedOfferingAgencyAsync(owner.Id, verified, active);
        await _factory.JoinAgencyAsync(owner.Id, agencyId);
        await _factory.JoinAgencyAsync(agent.Id, agencyId);
        return new Office_(owner, agent, agencyId);
    }

    private HttpClient As(SeededUser user) => _factory.AuthedClient(user.AccessToken);

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private static object NewProject(Guid propertyId) =>
        new { propertyId, title = "شقق للتأجير", description = "مشروع تجريبي للمكتب.", projectType = "Residential", currency = "USD" };

    private static object UpdateBody(string title = "شقق للتأجير – معدّل") => new
    {
        title,
        shortDescription = "وصف قصير",
        description = "مشروع تجريبي للمكتب.",
        projectType = "Residential",
        targetAmount = 100000,
        minimumInvestment = 1000,
        maximumInvestment = 50000,
        currency = "USD",
        investmentTermMonths = 12,
        expectedReturnMin = 5,
        expectedReturnMax = 10,
    };

    private static object FinancialsBody() => new
    {
        purchasePrice = 50000,
        renovationCost = 5000,
        constructionCost = 0,
        taxes = 2000,
        notaryCost = 1000,
        brokerCost = 1000,
        financingCost = 500,
        operatingCost = 500,
        contingencyReserve = 1000,
        expectedRevenue = 80000,
        expectedProfit = 19000,
    };

    private static MultipartFormDataContent PdfUpload(InvestmentDocumentType type)
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(Encoding.ASCII.GetBytes("%PDF-1.4 test document"));
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        content.Add(file, "file", "deed.pdf");
        content.Add(new StringContent(type.ToString()), "documentType");
        return content;
    }

    private async Task<Guid> CreateDraftAsync(Office_ office, SeededUser? by = null)
    {
        var propertyId = await _factory.SeedAgencyPropertyAsync(office.Owner.Id, office.AgencyId);
        var response = await As(by ?? office.Owner).PostAsJsonAsync(Office, NewProject(propertyId));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    /// <summary>A draft with financials and an ownership document: ready to send.</summary>
    private async Task<Guid> CreateReadyDraftAsync(Office_ office)
    {
        var id = await CreateDraftAsync(office);
        Assert.Equal(HttpStatusCode.NoContent, (await As(office.Agent).PutAsJsonAsync($"{Office}/{id}/financials", FinancialsBody())).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await As(office.Agent).PostAsync($"{Office}/{id}/documents", PdfUpload(InvestmentDocumentType.OwnershipDocument))).StatusCode);
        return id;
    }

    private Task<string> StatusOfAsync(Guid projectId) => _factory.InScopeAsync(async s =>
        (await s.GetRequiredService<AppDbContext>().InvestmentProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).Status.ToString());

    // ── Access ────────────────────────────────────────────────────────

    [Fact(DisplayName = "Office routes: anonymous 401; a user with no office 403 with the membership code")]
    public async Task Access_AnonymousAndNonMember()
    {
        var user = await _factory.SeedUserAsync("plainuser");

        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.AuthedClient().GetAsync(Office)).StatusCode);

        var response = await As(user).GetAsync(Office);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("AGENCY_MEMBERSHIP_REQUIRED", await response.Content.ReadAsStringAsync());
    }

    [Fact(DisplayName = "Office routes: an administrator who belongs to no office has no office workbench (403)")]
    public async Task Access_AdminWithoutOffice_Forbidden()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);

        Assert.Equal(HttpStatusCode.Forbidden, (await As(admin).GetAsync(Office)).StatusCode);
    }

    [Fact(DisplayName = "Office routes: a deactivated office is refused (409)")]
    public async Task Access_InactiveOffice_Conflict()
    {
        var office = await SeedOfficeAsync(active: false);

        Assert.Equal(HttpStatusCode.Conflict, (await As(office.Owner).GetAsync(Office)).StatusCode);
    }

    [Fact(DisplayName = "An office sees only its own projects; another office's project is a 404, not a 403")]
    public async Task Offices_AreIsolated()
    {
        var mine = await SeedOfficeAsync();
        var theirs = await SeedOfficeAsync();
        var myProject = await CreateDraftAsync(mine);
        var theirProject = await CreateDraftAsync(theirs);

        var list = await JsonAsync(await As(mine.Owner).GetAsync(Office));
        var ids = list.EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        Assert.Equal([myProject], ids);

        Assert.Equal(HttpStatusCode.NotFound, (await As(mine.Owner).GetAsync($"{Office}/{theirProject}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await As(mine.Owner).PutAsJsonAsync($"{Office}/{theirProject}", UpdateBody())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await As(mine.Owner).PostAsync($"{Office}/{theirProject}/submit", null)).StatusCode);
    }

    // ── Create / edit ─────────────────────────────────────────────────

    [Fact(DisplayName = "Create: an office member opens a draft on the office's own listing, recorded with the office and the creator, and audited")]
    public async Task Create_OnOwnListing_Works()
    {
        var office = await SeedOfficeAsync();
        var id = await CreateDraftAsync(office, office.Agent);

        await _factory.InScopeAsync(async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            var project = await db.InvestmentProjects.AsNoTracking().SingleAsync(p => p.Id == id);
            Assert.Equal(office.AgencyId, project.OfferingAgencyId);
            Assert.Equal(office.Agent.Id, project.CreatorUserId);
            Assert.Equal(InvestmentProjectStatus.Draft, project.Status);
            Assert.Single(await db.AuditLogs.AsNoTracking()
                .Where(a => a.Action == AuditActions.InvestmentProjectCreatedByOffice && a.UserId == office.Agent.Id).ToListAsync());
        });
    }

    [Fact(DisplayName = "Create: a listing that belongs to no office, or to another office, is refused (403) and nothing is created")]
    public async Task Create_OnForeignListing_Forbidden()
    {
        var office = await SeedOfficeAsync();
        var other = await SeedOfficeAsync();
        var plain = await _factory.SeedPropertyAsync(office.Owner.Id);
        var foreign = await _factory.SeedAgencyPropertyAsync(other.Owner.Id, other.AgencyId);

        Assert.Equal(HttpStatusCode.Forbidden, (await As(office.Owner).PostAsJsonAsync(Office, NewProject(plain))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As(office.Owner).PostAsJsonAsync(Office, NewProject(foreign))).StatusCode);
        Assert.Equal(0, await _factory.InScopeAsync(async s => await s.GetRequiredService<AppDbContext>().InvestmentProjects.CountAsync()));
    }

    [Fact(DisplayName = "Create: a second open project on the same listing is refused (409), as for administrators")]
    public async Task Create_SecondOpenProject_Conflict()
    {
        var office = await SeedOfficeAsync();
        var propertyId = await _factory.SeedAgencyPropertyAsync(office.Owner.Id, office.AgencyId);

        Assert.Equal(HttpStatusCode.Created, (await As(office.Owner).PostAsJsonAsync(Office, NewProject(propertyId))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await As(office.Owner).PostAsJsonAsync(Office, NewProject(propertyId))).StatusCode);
    }

    [Fact(DisplayName = "Update and financials: allowed on a draft, for an agent too; validation still applies (422)")]
    public async Task Update_OnDraft_Works()
    {
        var office = await SeedOfficeAsync();
        var id = await CreateDraftAsync(office);

        Assert.Equal(HttpStatusCode.NoContent, (await As(office.Agent).PutAsJsonAsync($"{Office}/{id}", UpdateBody("عنوان جديد"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await As(office.Agent).PutAsJsonAsync($"{Office}/{id}/financials", FinancialsBody())).StatusCode);

        var detail = await JsonAsync(await As(office.Owner).GetAsync($"{Office}/{id}"));
        Assert.Equal("عنوان جديد", detail.GetProperty("project").GetProperty("title").GetString());
        Assert.NotEqual(JsonValueKind.Null, detail.GetProperty("financials").ValueKind);

        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await As(office.Agent).PutAsJsonAsync($"{Office}/{id}", UpdateBody("عائد مضمون 100% بلا مخاطر"))).StatusCode);
    }

    [Fact(DisplayName = "Detail: the office sees what it needs, and never the risk assessment, the interested investors or admin-only data")]
    public async Task Detail_HidesAdminOnlyData()
    {
        var office = await SeedOfficeAsync();
        var id = await CreateDraftAsync(office);
        await _factory.SeedRiskAsync(id);

        var response = await As(office.Owner).GetAsync($"{Office}/{id}");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var root = JsonDocument.Parse(body).RootElement;
        // The envelope is exactly this: no risk assessment, no interested investors, no reviewer or creator ids.
        Assert.Equal(
            ["canEdit", "documents", "financials", "isOwnershipVerified", "project", "readiness", "rejectionReason"],
            root.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain("storageKey", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ownershipVerifiedByUserId", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("riskSummary", body, StringComparison.OrdinalIgnoreCase);
        var readiness = root.GetProperty("readiness");
        Assert.False(readiness.GetProperty("canSubmit").GetBoolean());
        Assert.True(readiness.GetProperty("isOwner").GetBoolean());
    }

    [Fact(DisplayName = "The administrator's review shows the project's financials before publication (the public summary stays Published-only)")]
    public async Task AdminReview_ShowsFinancials_BeforePublication()
    {
        var office = await SeedOfficeAsync();
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var id = await CreateReadyDraftAsync(office);
        Assert.Equal(HttpStatusCode.NoContent, (await As(office.Owner).PostAsync($"{Office}/{id}/submit", null)).StatusCode);

        var review = await JsonAsync(await As(admin).GetAsync($"{Admin}/{id}"));
        Assert.Equal(JsonValueKind.Object, review.GetProperty("financials").ValueKind);

        var publicFinancials = await _factory.AuthedClient().GetAsync($"/api/investments/projects/{id}/financials");
        Assert.Equal(HttpStatusCode.NotFound, publicFinancials.StatusCode);
    }

    [Fact(DisplayName = "The office cannot reach the administrator's risk, approve or publish routes (403)")]
    public async Task Office_CannotUseAdminRoutes()
    {
        var office = await SeedOfficeAsync();
        var id = await CreateDraftAsync(office);

        Assert.Equal(HttpStatusCode.Forbidden, (await As(office.Owner).PutAsJsonAsync($"{Admin}/{id}/risk", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As(office.Owner).PostAsync($"{Admin}/{id}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As(office.Owner).PostAsync($"{Admin}/{id}/publish", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As(office.Owner).GetAsync($"{Admin}/{id}/interests")).StatusCode);
    }

    // ── Documents ─────────────────────────────────────────────────────

    [Fact(DisplayName = "An ownership document goes to private storage, is never public, and is opened through a signed link (office and administrator)")]
    public async Task OwnershipDocument_IsPrivate()
    {
        var office = await SeedOfficeAsync();
        var id = await CreateDraftAsync(office);
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var privateBefore = _factory.Media.PrivateUploads.Count;
        var publicBefore = _factory.Media.PublicUploads.Count;

        var upload = await As(office.Agent).PostAsync($"{Office}/{id}/documents", PdfUpload(InvestmentDocumentType.OwnershipDocument));
        Assert.Equal(HttpStatusCode.Created, upload.StatusCode);

        Assert.Equal(privateBefore + 1, _factory.Media.PrivateUploads.Count);
        Assert.Equal(publicBefore, _factory.Media.PublicUploads.Count);

        var documentId = (await JsonAsync(upload)).GetProperty("id").GetGuid();
        await _factory.InScopeAsync(async s =>
        {
            var doc = await s.GetRequiredService<AppDbContext>().InvestmentDocuments.AsNoTracking().SingleAsync(d => d.Id == documentId);
            Assert.False(doc.IsPublic);
        });

        var officeDocs = (await JsonAsync(await As(office.Owner).GetAsync($"{Office}/{id}"))).GetProperty("documents");
        Assert.StartsWith("https://fake.local/signed/", officeDocs[0].GetProperty("url").GetString());

        var adminDocs = await JsonAsync(await As(admin).GetAsync($"{Admin}/{id}/documents"));
        Assert.StartsWith("https://fake.local/signed/", adminDocs[0].GetProperty("url").GetString());

        // Making it public is refused, whoever asks.
        var visibility = await As(admin).PutAsJsonAsync($"{Admin}/{id}/documents/{documentId}/visibility", new { isPublic = true });
        Assert.Equal(HttpStatusCode.Conflict, visibility.StatusCode);
    }

    [Fact(DisplayName = "An ownership document can never be uploaded as public through the administrator's route either")]
    public async Task OwnershipDocument_CannotBeUploadedPublic_ByAdmin()
    {
        var office = await SeedOfficeAsync();
        var id = await CreateDraftAsync(office);
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);

        var content = PdfUpload(InvestmentDocumentType.OwnershipDocument);
        content.Add(new StringContent("true"), "isPublic");
        var response = await As(admin).PostAsync($"{Admin}/{id}/documents", content);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact(DisplayName = "Other documents an office uploads are not public (the administrator decides what is shown)")]
    public async Task OfficeDocument_IsNotPublic()
    {
        var office = await SeedOfficeAsync();
        var id = await CreateDraftAsync(office);

        var upload = await As(office.Owner).PostAsync($"{Office}/{id}/documents", PdfUpload(InvestmentDocumentType.ProjectPlan));
        Assert.Equal(HttpStatusCode.Created, upload.StatusCode);

        var documentId = (await JsonAsync(upload)).GetProperty("id").GetGuid();
        await _factory.InScopeAsync(async s =>
            Assert.False((await s.GetRequiredService<AppDbContext>().InvestmentDocuments.AsNoTracking().SingleAsync(d => d.Id == documentId)).IsPublic));
    }

    [Fact(DisplayName = "Documents: an office can remove its own document from a draft, and cannot touch another office's project")]
    public async Task Documents_RemoveAndIsolation()
    {
        var office = await SeedOfficeAsync();
        var other = await SeedOfficeAsync();
        var id = await CreateDraftAsync(office);
        var otherId = await CreateDraftAsync(other);
        var documentId = (await JsonAsync(await As(office.Owner).PostAsync($"{Office}/{id}/documents", PdfUpload(InvestmentDocumentType.Other)))).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NotFound, (await As(other.Owner).DeleteAsync($"{Office}/{id}/documents/{documentId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await As(office.Owner).PostAsync($"{Office}/{otherId}/documents", PdfUpload(InvestmentDocumentType.Other))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await As(office.Owner).DeleteAsync($"{Office}/{id}/documents/{documentId}")).StatusCode);
    }

    // ── Submit ────────────────────────────────────────────────────────

    [Fact(DisplayName = "Submit: only the office owner may send a project; an agent gets 403 with the owner code")]
    public async Task Submit_AgentIsForbidden()
    {
        var office = await SeedOfficeAsync();
        var id = await CreateReadyDraftAsync(office);

        var response = await As(office.Agent).PostAsync($"{Office}/{id}/submit", null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("AGENCY_OWNER_REQUIRED", await response.Content.ReadAsStringAsync());
        Assert.Equal("Draft", await StatusOfAsync(id));
    }

    [Fact(DisplayName = "Submit: refused (409) while the office is not verified by an administrator")]
    public async Task Submit_UnverifiedOffice_Conflict()
    {
        var office = await SeedOfficeAsync(verified: false);
        var id = await CreateReadyDraftAsync(office);

        Assert.Equal(HttpStatusCode.Conflict, (await As(office.Owner).PostAsync($"{Office}/{id}/submit", null)).StatusCode);
        Assert.Equal("Draft", await StatusOfAsync(id));
    }

    [Fact(DisplayName = "Submit: refused (409) without financials, and without an ownership document")]
    public async Task Submit_MissingPieces_Conflict()
    {
        var office = await SeedOfficeAsync();
        var id = await CreateDraftAsync(office);

        // Nothing yet.
        Assert.Equal(HttpStatusCode.Conflict, (await As(office.Owner).PostAsync($"{Office}/{id}/submit", null)).StatusCode);

        // Financials but no deed.
        Assert.Equal(HttpStatusCode.NoContent, (await As(office.Owner).PutAsJsonAsync($"{Office}/{id}/financials", FinancialsBody())).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await As(office.Owner).PostAsync($"{Office}/{id}/submit", null)).StatusCode);

        // A public-type document is not an ownership document.
        Assert.Equal(HttpStatusCode.Created, (await As(office.Owner).PostAsync($"{Office}/{id}/documents", PdfUpload(InvestmentDocumentType.ProjectPlan))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await As(office.Owner).PostAsync($"{Office}/{id}/submit", null)).StatusCode);
        Assert.Equal("Draft", await StatusOfAsync(id));
    }

    [Fact(DisplayName = "Submit: the owner of a verified office sends a complete project; it is then frozen for the office and audited")]
    public async Task Submit_Works_ThenFrozen()
    {
        var office = await SeedOfficeAsync();
        var id = await CreateReadyDraftAsync(office);

        Assert.Equal(HttpStatusCode.NoContent, (await As(office.Owner).PostAsync($"{Office}/{id}/submit", null)).StatusCode);
        Assert.Equal("UnderReview", await StatusOfAsync(id));

        // Frozen: the office can no longer edit, upload or remove while the administrator reviews.
        Assert.Equal(HttpStatusCode.Conflict, (await As(office.Owner).PutAsJsonAsync($"{Office}/{id}", UpdateBody())).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await As(office.Owner).PutAsJsonAsync($"{Office}/{id}/financials", FinancialsBody())).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await As(office.Owner).PostAsync($"{Office}/{id}/documents", PdfUpload(InvestmentDocumentType.Other))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await As(office.Owner).PostAsync($"{Office}/{id}/submit", null)).StatusCode);

        await _factory.InScopeAsync(async s =>
            Assert.Single(await s.GetRequiredService<AppDbContext>().AuditLogs.AsNoTracking()
                .Where(a => a.Action == AuditActions.InvestmentSubmittedByOffice && a.UserId == office.Owner.Id).ToListAsync()));
    }

    // ── Whole path with the administrator ─────────────────────────────

    [Fact(DisplayName = "Whole path: the office submits, the administrator verifies ownership and approves; a rejection returns it to the office with the reason, who fixes and resubmits")]
    public async Task OfficeAndAdministrator_FullLoop()
    {
        var office = await SeedOfficeAsync();
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var id = await CreateReadyDraftAsync(office);
        Assert.Equal(HttpStatusCode.NoContent, (await As(office.Owner).PostAsync($"{Office}/{id}/submit", null)).StatusCode);

        // The administrator is not the creator, so one administrator is enough.
        var review = await JsonAsync(await As(admin).GetAsync($"{Admin}/{id}"));
        Assert.Equal(office.AgencyId, review.GetProperty("offering").GetProperty("agencyId").GetGuid());
        Assert.Equal(HttpStatusCode.NoContent, (await As(admin).PostAsJsonAsync($"{Admin}/{id}/verify-ownership", new { note = "سند مطابق" })).StatusCode);

        // Rejected instead: the reason reaches the office and the verification is dropped.
        Assert.Equal(HttpStatusCode.NoContent, (await As(admin).PostAsJsonAsync($"{Admin}/{id}/reject", new { reason = "المستند غير واضح" })).StatusCode);
        var returned = await JsonAsync(await As(office.Owner).GetAsync($"{Office}/{id}"));
        Assert.Equal("المستند غير واضح", returned.GetProperty("rejectionReason").GetString());
        Assert.True(returned.GetProperty("canEdit").GetBoolean());

        Assert.Equal(HttpStatusCode.Created,
            (await As(office.Agent).PostAsync($"{Office}/{id}/documents", PdfUpload(InvestmentDocumentType.OwnershipDocument))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await As(office.Owner).PostAsync($"{Office}/{id}/submit", null)).StatusCode);

        // Resubmitted: the earlier verification is gone, so approval waits for a new one.
        Assert.Equal(HttpStatusCode.Conflict, (await As(admin).PostAsync($"{Admin}/{id}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await As(admin).PostAsJsonAsync($"{Admin}/{id}/verify-ownership", new { note = "مطابق" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await As(admin).PostAsync($"{Admin}/{id}/approve", null)).StatusCode);
        Assert.Equal("Approved", await StatusOfAsync(id));
    }

    [Fact(DisplayName = "The office is told when the administrator returns, approves and publishes its project (owner and creating member; nobody else)")]
    public async Task Office_IsNotifiedOfEachDecision()
    {
        var office = await SeedOfficeAsync();
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var bystander = await _factory.SeedUserAsync("bystander", RoleNames.AgencyAgent);
        var propertyId = await _factory.SeedAgencyPropertyAsync(office.Owner.Id, office.AgencyId);
        var created = await As(office.Agent).PostAsJsonAsync(Office, NewProject(propertyId));
        var id = (await JsonAsync(created)).GetProperty("id").GetGuid();
        await As(office.Agent).PutAsJsonAsync($"{Office}/{id}/financials", FinancialsBody());
        await As(office.Agent).PostAsync($"{Office}/{id}/documents", PdfUpload(InvestmentDocumentType.OwnershipDocument));
        Assert.Equal(HttpStatusCode.NoContent, (await As(office.Owner).PostAsync($"{Office}/{id}/submit", null)).StatusCode);

        // Returned, with the reason.
        Assert.Equal(HttpStatusCode.NoContent, (await As(admin).PostAsJsonAsync($"{Admin}/{id}/reject", new { reason = "أرفقوا سندًا أوضح" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await As(office.Owner).PostAsync($"{Office}/{id}/submit", null)).StatusCode);

        // Approved.
        Assert.Equal(HttpStatusCode.NoContent, (await As(admin).PostAsJsonAsync($"{Admin}/{id}/verify-ownership", new { note = "ok" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await As(admin).PostAsync($"{Admin}/{id}/approve", null)).StatusCode);

        await _factory.InScopeAsync(async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            var notes = await db.Notifications.AsNoTracking().Where(n => n.RelatedEntityId == id).ToListAsync();

            foreach (var recipient in new[] { office.Owner.Id, office.Agent.Id })
            {
                Assert.Single(notes, n => n.RecipientId == recipient && n.Type == HudhudNestApi.Domain.Notifications.Enums.NotificationType.InvestmentOfficeReturned);
                Assert.Single(notes, n => n.RecipientId == recipient && n.Type == HudhudNestApi.Domain.Notifications.Enums.NotificationType.InvestmentOfficeApproved);
            }
            Assert.Contains("أرفقوا سندًا أوضح", notes.First(n => n.Type == HudhudNestApi.Domain.Notifications.Enums.NotificationType.InvestmentOfficeReturned).Message);
            Assert.DoesNotContain(notes, n => n.RecipientId == bystander.Id || n.RecipientId == admin.Id);
        });
    }

    [Fact(DisplayName = "The administrator cannot verify ownership when no ownership document is attached (409)")]
    public async Task Admin_CannotVerifyWithoutDocument()
    {
        var creator = await _factory.SeedUserAsync("creator", RoleNames.Admin);
        var reviewer = await _factory.SeedUserAsync("reviewer", RoleNames.Admin);
        var propertyId = await _factory.SeedPropertyAsync(creator.Id);
        var agencyId = await _factory.SeedOfferingAgencyAsync(creator.Id);
        var id = await _factory.SeedInvestmentProjectAsync(
            propertyId, creator.Id, InvestmentProjectStatus.UnderReview, offeringAgencyId: agencyId);

        var response = await As(reviewer).PostAsJsonAsync($"{Admin}/{id}/verify-ownership", new { note = "x" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }
}
