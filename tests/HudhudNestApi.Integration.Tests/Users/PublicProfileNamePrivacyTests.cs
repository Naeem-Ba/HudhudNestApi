using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Users;

/// <summary>
/// SEO/privacy batch 1 (S-10): the anonymous seller profile used to fall back to the full legal name when the user
/// had no display name. It now shows the same public name as the listing pages: DisplayName, else "First L.".
/// </summary>
public sealed class PublicProfileNamePrivacyTests : IAsyncLifetime
{
    private readonly InvestmentApiTestFactory _factory = new();

    public async Task InitializeAsync() => await _factory.PrepareDatabaseAsync();

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private async Task<string> AnonymousProfileNameAsync(Guid userId)
    {
        using var anonymous = _factory.CreateClient();
        var response = await anonymous.GetAsync($"/api/Users/{userId}/profile");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("displayName").GetString() ?? string.Empty;
    }

    [Fact(DisplayName = "The anonymous profile shows 'First L.' when there is no display name, never the full name")]
    public async Task Profile_WithoutDisplayName_ShowsFirstNameAndInitial()
    {
        var user = await _factory.SeedUserAsync("public-profile-name");

        string first = string.Empty, last = string.Empty;
        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            await db.UserAccounts.Where(a => a.Id == user.Id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.FirstName, "Layla")
                    .SetProperty(a => a.LastName, "Haddad")
                    .SetProperty(a => a.DisplayName, (string?)null));
            var account = await db.UserAccounts.AsNoTracking().SingleAsync(a => a.Id == user.Id);
            first = account.FirstName;
            last = account.LastName;
        });

        var shown = await AnonymousProfileNameAsync(user.Id);

        Assert.Equal("Layla H.", shown);
        Assert.DoesNotContain(last, shown);
        Assert.StartsWith(first, shown);
    }

    [Fact(DisplayName = "The anonymous profile keeps showing the display name the user chose")]
    public async Task Profile_WithDisplayName_ShowsIt()
    {
        var user = await _factory.SeedUserAsync("public-profile-name-chosen");

        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            await db.UserAccounts.Where(a => a.Id == user.Id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.FirstName, "Layla")
                    .SetProperty(a => a.LastName, "Haddad")
                    .SetProperty(a => a.DisplayName, "Layla Real Estate"));
        });

        Assert.Equal("Layla Real Estate", await AnonymousProfileNameAsync(user.Id));
    }
}
