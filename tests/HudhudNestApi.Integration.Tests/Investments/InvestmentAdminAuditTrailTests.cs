using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Investments.Enums;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.Investments;

/// <summary>
/// Investment audit INV-06/07: staff changes to the figures investors see, and staff reads of investors' contact
/// details, must leave an attributable audit row (who, what, before and after). The generic admin filter only
/// records the path.
/// </summary>
[Trait("Feature", "Investments")]
[Trait("Category", "AdminAuditTrail")]
public sealed class InvestmentAdminAuditTrailTests : IClassFixture<InvestmentApiTestFactory>, IAsyncLifetime
{
    private const string Admin = "/api/admin/investments/projects";

    private readonly InvestmentApiTestFactory _factory;

    public InvestmentAdminAuditTrailTests(InvestmentApiTestFactory factory) => _factory = factory;

    public Task InitializeAsync() => _factory.PrepareDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private static object Financials(decimal purchase, decimal revenue) => new
    {
        purchasePrice = purchase,
        renovationCost = 0m,
        constructionCost = 0m,
        taxes = 0m,
        notaryCost = 0m,
        brokerCost = 0m,
        financingCost = 0m,
        operatingCost = 0m,
        contingencyReserve = 0m,
        expectedRevenue = revenue,
        expectedProfit = 0m,
    };

    private Task<List<(Guid? UserId, string? Old, string? New)>> RowsAsync(string action) =>
        _factory.InScopeAsync(async s =>
        {
            var rows = await s.GetRequiredService<AppDbContext>().AuditLogs
                .Where(a => a.Action == action).OrderBy(a => a.Timestamp).ToListAsync();
            return rows.Select(a => (a.UserId, a.OldValue, a.NewValue)).ToList();
        });

    [Fact(DisplayName = "INV-06: financials changes are audited with who, old and new figures")]
    public async Task Financials_AreAudited()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var propertyId = await _factory.SeedStrangersPropertyAsync();
        var projectId = await _factory.SeedInvestmentProjectAsync(propertyId, admin.Id, InvestmentProjectStatus.Draft);
        var client = _factory.AuthedClient(admin.AccessToken);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"{Admin}/{projectId}/financials", Financials(1000m, 2000m))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"{Admin}/{projectId}/financials", Financials(1500m, 2500m))).StatusCode);

        var rows = await RowsAsync(AuditActions.InvestmentFinancialsChangedByAdmin);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(admin.Id, r.UserId));
        Assert.Null(rows[0].Old);
        Assert.Contains("1000", rows[0].New);
        Assert.Contains("1000", rows[1].Old);
        Assert.Contains("1500", rows[1].New);
        Assert.Contains(projectId.ToString(), rows[1].New);
    }

    [Fact(DisplayName = "INV-06: risk and progress changes are audited")]
    public async Task RiskAndProgress_AreAudited()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var propertyId = await _factory.SeedStrangersPropertyAsync();
        var projectId = await _factory.SeedInvestmentProjectAsync(propertyId, admin.Id, InvestmentProjectStatus.Published);
        var client = _factory.AuthedClient(admin.AccessToken);

        var risk = await client.PutAsJsonAsync($"{Admin}/{projectId}/risk", new
        {
            riskLevel = 1,
            marketRisk = 1,
            liquidityRisk = 1,
            projectRisk = 1,
            financingRisk = 1,
            developerRisk = 1,
            riskScore = 50,
            riskSummary = "ملخص",
        });
        Assert.Equal(HttpStatusCode.NoContent, risk.StatusCode);
        var riskUpdate = await client.PutAsJsonAsync($"{Admin}/{projectId}/risk", new
        {
            riskLevel = 3,
            marketRisk = 3,
            liquidityRisk = 1,
            projectRisk = 1,
            financingRisk = 1,
            developerRisk = 1,
            riskScore = 80,
            riskSummary = "ملخص",
        });
        Assert.Equal(HttpStatusCode.NoContent, riskUpdate.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"{Admin}/{projectId}/progress", new { raisedAmount = 10m })).StatusCode);

        var riskRows = await RowsAsync(AuditActions.InvestmentRiskChangedByAdmin);
        Assert.Equal(2, riskRows.Count);
        Assert.Contains("Medium", riskRows[1].Old);
        Assert.Contains("VeryHigh", riskRows[1].New);

        var progress = Assert.Single(await RowsAsync(AuditActions.InvestmentProgressChangedByAdmin));
        Assert.Equal(admin.Id, progress.UserId);
        Assert.Contains("10", progress.New);
    }

    [Fact(DisplayName = "INV-07: reading the interest list leaves a row with the count and never the investors' details")]
    public async Task InterestListRead_IsAudited_WithoutPersonalData()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var propertyId = await _factory.SeedPropertyAsync(admin.Id);
        var projectId = await _factory.SeedInvestmentProjectAsync(propertyId, admin.Id, InvestmentProjectStatus.Published);
        var investor = await _factory.SeedUserAsync("investor");
        Assert.Equal(HttpStatusCode.Created,
            (await _factory.AuthedClient(investor.AccessToken).PostAsync($"/api/investments/projects/{projectId}/interest", null)).StatusCode);

        var response = await _factory.AuthedClient(admin.AccessToken).GetAsync($"{Admin}/{projectId}/interests");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();

        var row = Assert.Single(await RowsAsync(AuditActions.InvestmentInterestListViewedByAdmin));
        Assert.Equal(admin.Id, row.UserId);
        Assert.Contains("\"count\":1", row.New);
        Assert.Contains(projectId.ToString(), row.New);
        Assert.DoesNotContain("@", row.New);
        Assert.DoesNotContain(investor.Id.ToString(), row.New);
        Assert.Contains(investor.Id.ToString(), body, StringComparison.OrdinalIgnoreCase);
    }
}
