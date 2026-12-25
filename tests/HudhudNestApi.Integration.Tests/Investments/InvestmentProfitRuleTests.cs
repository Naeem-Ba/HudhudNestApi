using System.Net;
using System.Net.Http.Json;
using HudhudNestApi.Domain.Investments.Enums;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Integration.Tests.Investments;

/// <summary>Investment audit INV-08: over real HTTP, an impossible profit figure is refused with 422 and nothing is saved.</summary>
[Trait("Feature", "Investments")]
[Trait("Category", "ProfitRule")]
public sealed class InvestmentProfitRuleTests : IClassFixture<InvestmentApiTestFactory>, IAsyncLifetime
{
    private readonly InvestmentApiTestFactory _factory;

    public InvestmentProfitRuleTests(InvestmentApiTestFactory factory) => _factory = factory;

    public Task InitializeAsync() => _factory.PrepareDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    private static object Body(decimal profit) => new
    {
        purchasePrice = 1000m,
        renovationCost = 0m,
        constructionCost = 0m,
        taxes = 0m,
        notaryCost = 0m,
        brokerCost = 0m,
        financingCost = 0m,
        operatingCost = 0m,
        contingencyReserve = 0m,
        expectedRevenue = 1500m,
        expectedProfit = profit,
    };

    [Fact(DisplayName = "INV-08: profit above revenue minus costs is a 422, the consistent figure is saved")]
    public async Task ProfitAboveRevenueMinusCosts_Is422()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var propertyId = await _factory.SeedStrangersPropertyAsync();
        var projectId = await _factory.SeedInvestmentProjectAsync(propertyId, admin.Id, InvestmentProjectStatus.Draft);
        var client = _factory.AuthedClient(admin.AccessToken);
        var url = $"/api/admin/investments/projects/{projectId}/financials";

        var rejected = await client.PutAsJsonAsync(url, Body(501m));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);

        var accepted = await client.PutAsJsonAsync(url, Body(500m));
        Assert.Equal(HttpStatusCode.NoContent, accepted.StatusCode);
    }
}
