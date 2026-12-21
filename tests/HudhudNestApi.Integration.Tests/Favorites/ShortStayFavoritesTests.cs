using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Investments;
using HudhudNestApi.Integration.Tests.TestInfrastructure;

namespace HudhudNestApi.Integration.Tests.Favorites;

/// <summary>
/// Short stays join the one favorites list that sale/rent listings already use: same endpoints family, same list,
/// every entry tagged with its listing kind. Real HTTP, real tokens, real Postgres. The sale/rent behaviour must not change.
/// </summary>
[Trait("Category", "Integration")]
[Trait("Feature", "ShortStay")]
public sealed class ShortStayFavoritesTests : IAsyncLifetime
{
    private readonly InvestmentApiTestFactory _factory = new();

    public async Task InitializeAsync() => await _factory.PrepareDatabaseAsync();

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"expected {(int)expected}, got {(int)response.StatusCode}: {body}");
        return string.IsNullOrWhiteSpace(body) ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private async Task<List<JsonElement>> ListAsync(HttpClient client)
        => (await Json(await client.GetAsync("/api/favorites"), HttpStatusCode.OK)).EnumerateArray().ToList();

    [Fact(DisplayName = "A short stay can be saved, appears in the shared list with its kind and price, and can be removed")]
    public async Task AddListRemove_ShortStay()
    {
        var host = await _factory.SeedUserAsync("host");
        var guest = await _factory.SeedUserAsync("guest");
        var stayId = await _factory.InScopeAsync(s => ShortStaySeed.SeedListingAsync(s, host.Id, "Sea view flat", pricePerNight: 80m));
        var client = _factory.AuthedClient(guest.AccessToken);

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync($"/api/favorites/short-stay/{stayId}", null)).StatusCode);

        var item = Assert.Single(await ListAsync(client));
        Assert.Equal("ShortStay", item.GetProperty("listingKind").GetString());
        Assert.Equal(stayId, item.GetProperty("propertyId").GetGuid());
        var details = item.GetProperty("property");
        Assert.Equal("Sea view flat", details.GetProperty("title").GetString());
        Assert.Equal("Damascus", details.GetProperty("city").GetString());
        Assert.Equal(80m, details.GetProperty("pricePerNight").GetDecimal());
        Assert.Equal(4, details.GetProperty("capacity").GetInt32());
        Assert.Equal(2, details.GetProperty("bedrooms").GetInt32());
        Assert.Equal("SYP", details.GetProperty("currencyCode").GetString());
        Assert.False(string.IsNullOrWhiteSpace(details.GetProperty("mainImageUrl").GetString()));

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/favorites/short-stay/{stayId}")).StatusCode);
        Assert.Empty(await ListAsync(client));
    }

    [Fact(DisplayName = "One list holds sale/rent listings and short stays, newest first, and the sale/rent entry is unchanged")]
    public async Task SharedList_MixesKinds_AndKeepsPropertyShape()
    {
        var host = await _factory.SeedUserAsync("host");
        var guest = await _factory.SeedUserAsync("guest");
        var propertyId = await _factory.SeedPropertyAsync(host.Id);
        var stayId = await _factory.InScopeAsync(s => ShortStaySeed.SeedListingAsync(s, host.Id));
        var client = _factory.AuthedClient(guest.AccessToken);

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync($"/api/favorites/{propertyId}", null)).StatusCode);
        await Task.Delay(30);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync($"/api/favorites/short-stay/{stayId}", null)).StatusCode);

        var items = await ListAsync(client);
        Assert.Equal(2, items.Count);
        Assert.Equal("ShortStay", items[0].GetProperty("listingKind").GetString()); // saved last, listed first
        var property = items[1];
        Assert.Equal("Property", property.GetProperty("listingKind").GetString());
        Assert.Equal(propertyId, property.GetProperty("propertyId").GetGuid());
        // The fields the existing client reads are all still there.
        foreach (var field in new[] { "title", "city", "countryCode", "coldRent", "purchasePrice", "mainImageUrl", "warmRent", "currencyCode" })
            Assert.True(property.GetProperty("property").TryGetProperty(field, out _), $"missing {field}");

        // Removing one kind leaves the other alone.
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/favorites/short-stay/{stayId}")).StatusCode);
        var rest = Assert.Single(await ListAsync(client));
        Assert.Equal(propertyId, rest.GetProperty("propertyId").GetGuid());
    }

    [Fact(DisplayName = "A property and a short stay with the same id are two different favorites")]
    public async Task SameId_InBothTables_NeverCollides()
    {
        var host = await _factory.SeedUserAsync("host");
        var guest = await _factory.SeedUserAsync("guest");
        var shared = Guid.NewGuid();
        await _factory.InScopeAsync(s => ShortStaySeed.SeedPropertyAsync(s, host.Id, shared));
        await _factory.InScopeAsync(s => ShortStaySeed.SeedListingAsync(s, host.Id, forcedId: shared));
        var client = _factory.AuthedClient(guest.AccessToken);

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync($"/api/favorites/{shared}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync($"/api/favorites/short-stay/{shared}", null)).StatusCode);

        var items = await ListAsync(client);
        Assert.Equal(2, items.Count);
        Assert.Contains(items, i => i.GetProperty("listingKind").GetString() == "Property");
        Assert.Contains(items, i => i.GetProperty("listingKind").GetString() == "ShortStay");

        // Removing the property favorite does not touch the short stay saved under the same id.
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/favorites/{shared}")).StatusCode);
        var rest = Assert.Single(await ListAsync(client));
        Assert.Equal("ShortStay", rest.GetProperty("listingKind").GetString());
    }

    [Fact(DisplayName = "Saving twice is a conflict, removing something not saved and saving something missing are 404")]
    public async Task Duplicate_Missing_AndWrongKind()
    {
        var host = await _factory.SeedUserAsync("host");
        var guest = await _factory.SeedUserAsync("guest");
        var propertyId = await _factory.SeedPropertyAsync(host.Id);
        var stayId = await _factory.InScopeAsync(s => ShortStaySeed.SeedListingAsync(s, host.Id));
        var client = _factory.AuthedClient(guest.AccessToken);

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync($"/api/favorites/short-stay/{stayId}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/favorites/short-stay/{stayId}", null)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/favorites/short-stay/{Guid.NewGuid()}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/favorites/short-stay/{Guid.NewGuid()}")).StatusCode);

        // The sale/rent routes never accept a short-stay id, and the short-stay routes never accept a property id.
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/favorites/{stayId}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/favorites/short-stay/{propertyId}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/favorites/{stayId}")).StatusCode);
    }

    [Fact(DisplayName = "An unpublished short stay cannot be saved by others, disappears from the list, and comes back when published again")]
    public async Task Unpublished_IsHidden_ButNotLost()
    {
        var host = await _factory.SeedUserAsync("host");
        var guest = await _factory.SeedUserAsync("guest");
        var draftId = await _factory.InScopeAsync(s => ShortStaySeed.SeedListingAsync(s, host.Id, published: false));
        var liveId = await _factory.InScopeAsync(s => ShortStaySeed.SeedListingAsync(s, host.Id, "Live stay"));
        var client = _factory.AuthedClient(guest.AccessToken);

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/favorites/short-stay/{draftId}", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync($"/api/favorites/short-stay/{liveId}", null)).StatusCode);
        await _factory.InScopeAsync(s => ShortStaySeed.SetPublishedAsync(s, liveId, published: false));
        Assert.Empty(await ListAsync(client));

        // The row was kept: publishing again brings the favorite back.
        await _factory.InScopeAsync(s => ShortStaySeed.SetPublishedAsync(s, liveId, published: true));
        var back = Assert.Single(await ListAsync(client));
        Assert.Equal(liveId, back.GetProperty("propertyId").GetGuid());

        // The host may save their own draft (same rule as for properties).
        var hostClient = _factory.AuthedClient(host.AccessToken);
        Assert.Equal(HttpStatusCode.Created, (await hostClient.PostAsync($"/api/favorites/short-stay/{draftId}", null)).StatusCode);
    }

    [Fact(DisplayName = "A deleted short stay is not listed and cannot be saved")]
    public async Task Deleted_IsNotListed()
    {
        var host = await _factory.SeedUserAsync("host");
        var guest = await _factory.SeedUserAsync("guest");
        var stayId = await _factory.InScopeAsync(s => ShortStaySeed.SeedListingAsync(s, host.Id));
        var client = _factory.AuthedClient(guest.AccessToken);

        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync($"/api/favorites/short-stay/{stayId}", null)).StatusCode);
        await _factory.InScopeAsync(s => ShortStaySeed.SoftDeleteAsync(s, stayId, host.Id));

        Assert.Empty(await ListAsync(client));
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/favorites/short-stay/{stayId}", null)).StatusCode);
    }

    [Fact(DisplayName = "Favorites of one user are invisible to another, and anonymous calls are refused")]
    public async Task Isolation_AndAuthentication()
    {
        var host = await _factory.SeedUserAsync("host");
        var first = await _factory.SeedUserAsync("first");
        var second = await _factory.SeedUserAsync("second");
        var stayId = await _factory.InScopeAsync(s => ShortStaySeed.SeedListingAsync(s, host.Id));

        var firstClient = _factory.AuthedClient(first.AccessToken);
        Assert.Equal(HttpStatusCode.Created, (await firstClient.PostAsync($"/api/favorites/short-stay/{stayId}", null)).StatusCode);

        var secondClient = _factory.AuthedClient(second.AccessToken);
        Assert.Empty(await ListAsync(secondClient));
        Assert.Equal(HttpStatusCode.NotFound, (await secondClient.DeleteAsync($"/api/favorites/short-stay/{stayId}")).StatusCode);
        Assert.Single(await ListAsync(firstClient));

        var anonymous = _factory.AuthedClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync($"/api/favorites/short-stay/{stayId}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.DeleteAsync($"/api/favorites/short-stay/{stayId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/favorites")).StatusCode);
    }

    [Fact(DisplayName = "The account data export lists saved short stays next to saved properties, each with its kind")]
    public async Task AccountExport_IncludesShortStayFavorites()
    {
        var host = await _factory.SeedUserAsync("host");
        var guest = await _factory.SeedUserAsync("guest");
        var stayId = await _factory.InScopeAsync(s => ShortStaySeed.SeedListingAsync(s, host.Id, "Export chalet"));
        var propertyId = await _factory.SeedPropertyAsync(host.Id);
        var client = _factory.AuthedClient(guest.AccessToken);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync($"/api/favorites/short-stay/{stayId}", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync($"/api/favorites/{propertyId}", null)).StatusCode);

        var export = await Json(await client.GetAsync("/api/users/me/export"), HttpStatusCode.OK);

        var favorites = export.GetProperty("favorites").EnumerateArray().ToList();
        Assert.Equal(2, favorites.Count);
        var stay = Assert.Single(favorites, f => f.GetProperty("listingKind").GetString() == "ShortStay");
        Assert.Equal(stayId, stay.GetProperty("propertyId").GetGuid());
        Assert.Equal("Export chalet", stay.GetProperty("propertyTitle").GetString());
        var property = Assert.Single(favorites, f => f.GetProperty("listingKind").GetString() == "Property");
        Assert.Equal(propertyId, property.GetProperty("propertyId").GetGuid());
    }

    [Fact(DisplayName = "The database refuses a short-stay favorite that points at no short stay")]
    public async Task ForeignKey_RefusesUnknownListing()
    {
        var guest = await _factory.SeedUserAsync("guest");

        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            db.ShortStayFavorites.Add(new HudhudNestApi.Domain.ShortStay.Entities.ShortStayFavorite
            {
                UserId = guest.Id,
                ShortStayListingId = Guid.NewGuid()
            });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        });
    }
}
