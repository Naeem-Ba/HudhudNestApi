using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Domain.Investments.Enums;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.Investments;

/// <summary>
/// Investment audit 2026-12-01 (INV-02, INV-03). An administrator's take-down of a listing hides it everywhere on the
/// site; the investment project built on it used to stay public and open to new interest, and a new project could be
/// created on it.
/// </summary>
[Trait("Feature", "Investments")]
[Trait("Category", "TakenDownProperty")]
public sealed class InvestmentTakenDownPropertyTests : IClassFixture<InvestmentApiTestFactory>, IAsyncLifetime
{
    private readonly InvestmentApiTestFactory _factory;

    public InvestmentTakenDownPropertyTests(InvestmentApiTestFactory factory) => _factory = factory;

    public Task InitializeAsync() => _factory.PrepareDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private Task SetTakenDownAsync(Guid propertyId, Guid adminId, bool takenDown) =>
        _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var property = await db.Properties.FirstAsync(p => p.Id == propertyId);
            if (takenDown)
                property.TakeDown(adminId, "fraud report");
            else
                property.RestoreFromTakeDown();
            await db.SaveChangesAsync();
        });

    private async Task<(SeededUser Admin, Guid PropertyId, Guid ProjectId)> SeedPublishedAsync()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var propertyId = await _factory.SeedPropertyAsync(admin.Id);
        var projectId = await _factory.SeedInvestmentProjectAsync(propertyId, admin.Id, InvestmentProjectStatus.Published);
        await _factory.SeedFinancialsAsync(projectId);
        await _factory.SeedRiskAsync(projectId);
        await _factory.SeedDocumentAsync(projectId, isPublic: true);
        return (admin, propertyId, projectId);
    }

    [Fact(DisplayName = "Taken-down property: its project vanishes from the public list, detail, financials, risk, documents, updates and calculator")]
    public async Task TakenDown_HidesProjectOnEveryPublicRead()
    {
        var (admin, propertyId, projectId) = await SeedPublishedAsync();
        var client = _factory.AuthedClient();

        // Before the take-down everything is reachable (proves the assertions below test the take-down, not a fixture gap).
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/investments/projects/{projectId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/investments/projects/{projectId}/financials")).StatusCode);

        await SetTakenDownAsync(propertyId, admin.Id, takenDown: true);

        foreach (var sub in new[] { "", "/financials", "/risk" })
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/investments/projects/{projectId}{sub}")).StatusCode);

        Assert.Equal("[]", await (await client.GetAsync($"/api/investments/projects/{projectId}/documents")).Content.ReadAsStringAsync());
        Assert.Equal("[]", await (await client.GetAsync($"/api/investments/projects/{projectId}/updates")).Content.ReadAsStringAsync());

        var list = await (await client.GetAsync("/api/investments/projects?pageSize=100")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(projectId.ToString(), list, StringComparison.OrdinalIgnoreCase);

        var calc = await client.PostAsJsonAsync($"/api/investments/projects/{projectId}/calculator", new { amount = 5000, termMonths = 12 });
        Assert.Equal(HttpStatusCode.NotFound, calc.StatusCode);
    }

    [Fact(DisplayName = "Taken-down property: nobody can express interest or add the project to a watchlist, and earlier entries disappear from the user's lists")]
    public async Task TakenDown_BlocksNewInterestAndHidesOldEntries()
    {
        var (admin, propertyId, projectId) = await SeedPublishedAsync();
        var investor = await _factory.SeedUserAsync("investor", RoleNames.User);
        var late = await _factory.SeedUserAsync("late", RoleNames.User);
        var client = _factory.AuthedClient(investor.AccessToken);

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync($"/api/investments/projects/{projectId}/interest", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync($"/api/investments/projects/{projectId}/watchlist", null)).StatusCode);

        await SetTakenDownAsync(propertyId, admin.Id, takenDown: true);

        var lateClient = _factory.AuthedClient(late.AccessToken);
        Assert.Equal(HttpStatusCode.NotFound, (await lateClient.PostAsync($"/api/investments/projects/{projectId}/interest", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await lateClient.PostAsync($"/api/investments/projects/{projectId}/watchlist", null)).StatusCode);

        Assert.DoesNotContain(projectId.ToString(), await (await client.GetAsync("/api/investments/interests")).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(projectId.ToString(), await (await client.GetAsync("/api/investments/watchlist")).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact(DisplayName = "Taken-down property: lifting the take-down brings the project back (reversible, nothing was deleted)")]
    public async Task RestoreFromTakeDown_BringsProjectBack()
    {
        var (admin, propertyId, projectId) = await SeedPublishedAsync();
        var client = _factory.AuthedClient();

        await SetTakenDownAsync(propertyId, admin.Id, takenDown: true);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/investments/projects/{projectId}")).StatusCode);

        await SetTakenDownAsync(propertyId, admin.Id, takenDown: false);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/investments/projects/{projectId}")).StatusCode);
    }

    [Fact(DisplayName = "Taken-down property: the admin review still opens the project")]
    public async Task TakenDown_AdminReviewStillWorks()
    {
        var (admin, propertyId, projectId) = await SeedPublishedAsync();
        await SetTakenDownAsync(propertyId, admin.Id, takenDown: true);

        var response = await _factory.AuthedClient(admin.AccessToken).GetAsync($"/api/admin/investments/projects/{projectId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact(DisplayName = "Taken-down property: creating an investment project on it is refused with 409")]
    public async Task Create_OnTakenDownProperty_Returns409()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var propertyId = await _factory.SeedPropertyAsync(admin.Id);
        var offeringAgencyId = await _factory.SeedOfferingAgencyAsync(admin.Id);
        await SetTakenDownAsync(propertyId, admin.Id, takenDown: true);

        var response = await _factory.AuthedClient(admin.AccessToken).PostAsJsonAsync("/api/admin/investments/projects",
            new { propertyId, title = "T", description = "D", projectType = "Residential", currency = "USD", offeringAgencyId });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);

        var count = await _factory.InScopeAsync(async services =>
            await services.GetRequiredService<AppDbContext>().InvestmentProjects.CountAsync());
        Assert.Equal(0, count);
    }
}
