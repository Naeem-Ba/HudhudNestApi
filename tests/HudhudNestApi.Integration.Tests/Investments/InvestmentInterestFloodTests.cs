using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Domain.Investments.Enums;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.Investments;

/// <summary>
/// Investment audit INV-05: one account toggling "I am interested" on and off used to write a new notice for
/// every admin on each round and had no request limit on these endpoints.
/// </summary>
[Trait("Feature", "Investments")]
[Trait("Category", "InterestFlood")]
public sealed class InvestmentInterestFloodTests : IClassFixture<InvestmentApiTestFactory>, IAsyncLifetime
{
    private const string Public = "/api/investments";

    private readonly InvestmentApiTestFactory _factory;

    public InvestmentInterestFloodTests(InvestmentApiTestFactory factory) => _factory = factory;

    public Task InitializeAsync() => _factory.PrepareDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact(DisplayName = "INV-05: express/withdraw loops notify each admin once per day and are rate limited per user")]
    public async Task ToggleLoop_NotifiesOnce_AndIsLimited()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var propertyId = await _factory.SeedPropertyAsync(admin.Id);
        var projectId = await _factory.SeedInvestmentProjectAsync(propertyId, admin.Id, InvestmentProjectStatus.Published);
        var investor = await _factory.SeedUserAsync("investor");
        var client = _factory.AuthedClient(investor.AccessToken);

        var sawTooManyRequests = false;
        for (var i = 0; i < 80 && !sawTooManyRequests; i++)
        {
            var post = await client.PostAsync($"{Public}/projects/{projectId}/interest", null);
            sawTooManyRequests = post.StatusCode == HttpStatusCode.TooManyRequests;
            if (sawTooManyRequests) break;
            Assert.Equal(HttpStatusCode.Created, post.StatusCode);

            var delete = await client.DeleteAsync($"{Public}/projects/{projectId}/interest");
            sawTooManyRequests = delete.StatusCode == HttpStatusCode.TooManyRequests;
            if (!sawTooManyRequests)
                Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        }

        Assert.True(sawTooManyRequests, "The 61st write of a minute by one user must be answered with 429.");

        var notices = await _factory.InScopeAsync(async s => await s.GetRequiredService<AppDbContext>().Notifications
            .CountAsync(n => n.RecipientId == admin.Id && n.Type == NotificationType.InvestmentInterestReceived));
        Assert.Equal(1, notices);
    }

    [Fact(DisplayName = "INV-05: the watchlist write endpoints are rate limited per user, another user is not affected")]
    public async Task Watchlist_IsLimitedPerUser()
    {
        var admin = await _factory.SeedUserAsync("admin", RoleNames.Admin);
        var propertyId = await _factory.SeedPropertyAsync(admin.Id);
        var projectId = await _factory.SeedInvestmentProjectAsync(propertyId, admin.Id, InvestmentProjectStatus.Published);
        var noisy = _factory.AuthedClient((await _factory.SeedUserAsync("noisy")).AccessToken);
        var quiet = _factory.AuthedClient((await _factory.SeedUserAsync("quiet")).AccessToken);

        var limited = false;
        for (var i = 0; i < 80 && !limited; i++)
        {
            var response = await noisy.PostAsync($"{Public}/projects/{projectId}/watchlist", null);
            limited = response.StatusCode == HttpStatusCode.TooManyRequests;
        }

        Assert.True(limited);
        var other = await quiet.PostAsync($"{Public}/projects/{projectId}/watchlist", null);
        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
    }
}
