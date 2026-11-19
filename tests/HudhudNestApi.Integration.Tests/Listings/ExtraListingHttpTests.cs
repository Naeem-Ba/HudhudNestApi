using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Listings.Enums;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Persistence.Seeds;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Listings;

/// <summary>
/// Paying for one more listing, over real HTTP and PostgreSQL: a free-plan owner at the limit is refused, records a request,
/// still cannot publish until an administrator confirms the payment, then publishes exactly one listing and is refused again.
/// </summary>
[Trait("Feature", "ExtraListing")]
public sealed class ExtraListingHttpTests : IAsyncLifetime
{
    private readonly InvestmentApiTestFactory _factory = new();
    private int _gov, _propertyTypeId;

    public async Task InitializeAsync()
    {
        await _factory.PrepareDatabaseAsync();
        await _factory.InScopeAsync(services => DatabaseSeeder.SeedAsync(services));
        await _factory.InScopeAsync(services => services.GetRequiredService<ICommonLookupService>().RefreshAllAsync());
        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            _gov = (await db.Governorates.AsNoTracking().OrderBy(g => g.Id).FirstAsync()).Id;
            _propertyTypeId = (await db.PropertyTypes.AsNoTracking().OrderBy(t => t.Id).FirstAsync()).Id;
        });
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
        => (await response.Content.ReadFromJsonAsync<JsonElement>())!;

    private Task<HttpResponseMessage> CreateAsync(SeededUser user)
        => _factory.AuthedClient(user.AccessToken).PostAsJsonAsync("/api/properties", new
        {
            title = "شقة للبيع في دمشق",
            description = "وصف كامل وتفصيلي لهذا العقار يشرح مساحته وموقعه بدقة",
            listingType = "ForSale",
            street = "",
            city = "",
            countryCode = "SY",
            governorateId = _gov,
            propertyTypeId = _propertyTypeId,
            purchasePrice = 250000m,
            currencyCode = "USD",
            rooms = 3,
            area = 120m,
            heatingType = "Central",
            legalStatus = "GreenDeed",
        });

    private Task SeedActiveListingAsync(Guid ownerId)
        => _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var property = Property.Create($"Active {Guid.NewGuid():N}", "Integration test property", ownerId, ListingType.ForSale);
            property.GovernorateId = _gov;
            db.Properties.Add(property);
            await db.SaveChangesAsync(CancellationToken.None);
        });

    [Fact(DisplayName = "Free owner at the limit: request is pending, nothing is granted until the admin approves, then exactly one listing")]
    public async Task PayForOneMoreListing_EndToEnd()
    {
        var admin = await _factory.SeedUserAsync("xl-admin", RoleNames.Admin);
        var owner = await _factory.SeedUserAsync("xl-owner");
        var ownerClient = _factory.AuthedClient(owner.AccessToken);
        var adminClient = _factory.AuthedClient(admin.AccessToken);

        Assert.Equal(HttpStatusCode.NoContent,
            (await ownerClient.PostAsJsonAsync("/api/users/me/plan", new { tier = "free" })).StatusCode);
        await SeedActiveListingAsync(owner.Id);

        // At the limit: creating is refused, and the status says a purchase is possible.
        var refused = await CreateAsync(owner);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);

        var status = await Json(await ownerClient.GetAsync("/api/extra-listing"));
        Assert.True(status.GetProperty("canRequest").GetBoolean());
        Assert.Equal(1.0m, status.GetProperty("priceUsd").GetDecimal());

        // Requesting records a pending request; asking again returns the same one.
        var request = await ownerClient.PostAsync("/api/extra-listing/request", null);
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
        var requestId = (await Json(request)).GetProperty("requestId").GetGuid();
        var again = await Json(await ownerClient.PostAsync("/api/extra-listing/request", null));
        Assert.Equal(requestId, again.GetProperty("requestId").GetGuid());

        // A request alone grants nothing.
        Assert.Equal(HttpStatusCode.Conflict, (await CreateAsync(owner)).StatusCode);

        var queue = await Json(await adminClient.GetAsync("/api/admin/payment-requests"));
        var row = Assert.Single(queue.GetProperty("extraListings").EnumerateArray());
        Assert.Equal(requestId, row.GetProperty("requestId").GetGuid());

        // Only an administrator can decide.
        Assert.Equal(HttpStatusCode.Forbidden, (await ownerClient.PostAsJsonAsync(
            $"/api/admin/payment-requests/extra-listings/{requestId}/approve", new { })).StatusCode);

        var approve = await adminClient.PostAsJsonAsync(
            $"/api/admin/payment-requests/extra-listings/{requestId}/approve", new { reason = "paid" });
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await adminClient.PostAsJsonAsync(
            $"/api/admin/payment-requests/extra-listings/{requestId}/approve", new { })).StatusCode);

        var afterApprove = await Json(await ownerClient.GetAsync("/api/extra-listing"));
        Assert.Equal(1, afterApprove.GetProperty("availableCredits").GetInt32());

        // The permission buys exactly one listing.
        var created = await CreateAsync(owner);
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await CreateAsync(owner)).StatusCode);

        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var stored = await db.Set<ExtraListingRequest>().AsNoTracking().SingleAsync(r => r.Id == requestId);
            Assert.Equal(ExtraListingRequestStatus.Used, stored.Status);
            Assert.NotNull(stored.UsedForPropertyId);
        });

        Assert.Equal(0, (await Json(await ownerClient.GetAsync("/api/extra-listing"))).GetProperty("availableCredits").GetInt32());
    }

    [Fact(DisplayName = "A rejected request grants nothing and the owner may ask again")]
    public async Task RejectedRequest_GrantsNothing_AndCanBeRepeated()
    {
        var admin = await _factory.SeedUserAsync("xl-admin2", RoleNames.Admin);
        var owner = await _factory.SeedUserAsync("xl-owner2");
        var ownerClient = _factory.AuthedClient(owner.AccessToken);
        var adminClient = _factory.AuthedClient(admin.AccessToken);

        await ownerClient.PostAsJsonAsync("/api/users/me/plan", new { tier = "free" });
        await SeedActiveListingAsync(owner.Id);

        var requestId = (await Json(await ownerClient.PostAsync("/api/extra-listing/request", null))).GetProperty("requestId").GetGuid();
        var reject = await adminClient.PostAsJsonAsync(
            $"/api/admin/payment-requests/extra-listings/{requestId}/reject", new { reason = "no payment" });
        Assert.Equal(HttpStatusCode.OK, reject.StatusCode);

        Assert.Equal(HttpStatusCode.Conflict, (await CreateAsync(owner)).StatusCode);
        var second = await ownerClient.PostAsync("/api/extra-listing/request", null);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        Assert.NotEqual(requestId, (await Json(second)).GetProperty("requestId").GetGuid());
    }

    [Fact(DisplayName = "An owner with room cannot buy a listing, and the endpoints need a login")]
    public async Task WithRoom_IsRefused_AndAnonymousIsUnauthorized()
    {
        var owner = await _factory.SeedUserAsync("xl-owner3");
        var ownerClient = _factory.AuthedClient(owner.AccessToken);
        await ownerClient.PostAsJsonAsync("/api/users/me/plan", new { tier = "free" });

        var request = await ownerClient.PostAsync("/api/extra-listing/request", null);
        Assert.Equal(HttpStatusCode.Conflict, request.StatusCode);

        var anonymous = _factory.AuthedClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/extra-listing")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/extra-listing/request", null)).StatusCode);
    }
}
