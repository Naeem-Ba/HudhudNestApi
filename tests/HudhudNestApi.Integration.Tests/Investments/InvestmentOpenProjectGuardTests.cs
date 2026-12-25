using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Domain.Investments.Enums;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.Investments;

/// <summary>
/// Investment audit 2026-12-01 (INV-04). Two live offers on the same asset contradict each other, and the API used to
/// accept as many as the admin typed. One property carries at most one project that is not Closed or Rejected.
/// </summary>
[Trait("Feature", "Investments")]
[Trait("Category", "OpenProjectGuard")]
public sealed class InvestmentOpenProjectGuardTests : IClassFixture<InvestmentApiTestFactory>, IAsyncLifetime
{
    private readonly InvestmentApiTestFactory _factory;

    public InvestmentOpenProjectGuardTests(InvestmentApiTestFactory factory) => _factory = factory;

    public Task InitializeAsync() => _factory.PrepareDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private static object NewProject(Guid propertyId, string title, Guid offeringAgencyId) =>
        new { propertyId, title, description = "Integration test", projectType = "Residential", currency = "USD", offeringAgencyId };

    [Fact(DisplayName = "A second open project on the same property is refused with 409 and nothing is created")]
    public async Task SecondOpenProject_SameProperty_Returns409()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var agency = await _factory.SeedOfferingAgencyAsync(admin.Id);
        var propertyId = await _factory.SeedPropertyAsync(admin.Id);
        var client = _factory.AuthedClient(admin.AccessToken);

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/admin/investments/projects", NewProject(propertyId, "First", agency))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/admin/investments/projects", NewProject(propertyId, "Second", agency))).StatusCode);

        var count = await _factory.InScopeAsync(async s => await s.GetRequiredService<AppDbContext>().InvestmentProjects.CountAsync());
        Assert.Equal(1, count);
    }

    [Fact(DisplayName = "A different property is unaffected by the guard")]
    public async Task OtherProperty_IsNotBlocked()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var agency = await _factory.SeedOfferingAgencyAsync(admin.Id);
        var first = await _factory.SeedPropertyAsync(admin.Id);
        var second = await _factory.SeedPropertyAsync(admin.Id);
        var client = _factory.AuthedClient(admin.AccessToken);

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/admin/investments/projects", NewProject(first, "A", agency))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/admin/investments/projects", NewProject(second, "B", agency))).StatusCode);
    }

    [Theory(DisplayName = "Every in-play status blocks a new project on the property")]
    [InlineData(InvestmentProjectStatus.Draft)]
    [InlineData(InvestmentProjectStatus.UnderReview)]
    [InlineData(InvestmentProjectStatus.Approved)]
    [InlineData(InvestmentProjectStatus.Scheduled)]
    [InlineData(InvestmentProjectStatus.Published)]
    [InlineData(InvestmentProjectStatus.Suspended)]
    public async Task InPlayStatus_Blocks(InvestmentProjectStatus status)
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var agency = await _factory.SeedOfferingAgencyAsync(admin.Id);
        var propertyId = await _factory.SeedPropertyAsync(admin.Id);
        await _factory.SeedInvestmentProjectAsync(propertyId, admin.Id, status);

        var response = await _factory.AuthedClient(admin.AccessToken)
            .PostAsJsonAsync("/api/admin/investments/projects", NewProject(propertyId, "Another", agency));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Theory(DisplayName = "A Closed or Rejected project no longer blocks a new one")]
    [InlineData(InvestmentProjectStatus.Closed)]
    [InlineData(InvestmentProjectStatus.Rejected)]
    public async Task EndedStatus_DoesNotBlock(InvestmentProjectStatus status)
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var agency = await _factory.SeedOfferingAgencyAsync(admin.Id);
        var propertyId = await _factory.SeedPropertyAsync(admin.Id);
        await _factory.SeedInvestmentProjectAsync(propertyId, admin.Id, status);

        var response = await _factory.AuthedClient(admin.AccessToken)
            .PostAsJsonAsync("/api/admin/investments/projects", NewProject(propertyId, "Fresh start", agency));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact(DisplayName = "A rejected project cannot be sent back for review while another one on the same property is open")]
    public async Task ResubmitRejected_WhileAnotherIsOpen_Returns409()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var propertyId = await _factory.SeedStrangersPropertyAsync();
        var rejected = await _factory.SeedInvestmentProjectAsync(propertyId, admin.Id, InvestmentProjectStatus.Rejected);
        await _factory.SeedInvestmentProjectAsync(propertyId, admin.Id, InvestmentProjectStatus.Draft);

        var response = await _factory.AuthedClient(admin.AccessToken)
            .PostAsync($"/api/admin/investments/projects/{rejected}/submit-review", null);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact(DisplayName = "A rejected project can still be sent back for review when nothing else is open")]
    public async Task ResubmitRejected_Alone_Works()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var propertyId = await _factory.SeedStrangersPropertyAsync();
        var rejected = await _factory.SeedInvestmentProjectAsync(propertyId, admin.Id, InvestmentProjectStatus.Rejected);

        var response = await _factory.AuthedClient(admin.AccessToken)
            .PostAsync($"/api/admin/investments/projects/{rejected}/submit-review", null);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }
}
