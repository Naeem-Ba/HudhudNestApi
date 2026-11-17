using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Listings;

/// <summary>
/// PUT /api/properties/{id} with ClearFields over real HTTP and PostgreSQL: the owner can empty optional fields they
/// entered earlier, null alone still keeps them, and a bad name is a 422 that changes nothing.
/// </summary>
public sealed class UpdatePropertyClearFieldsApiTests : IAsyncLifetime
{
    private readonly InvestmentApiTestFactory _factory = new();
    private SeededUser _owner = null!;
    private Guid _propertyId;

    public async Task InitializeAsync()
    {
        await _factory.PrepareDatabaseAsync();
        _owner = await _factory.SeedUserAsync("clear-owner");
        _propertyId = await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var property = Property.Create($"Clear {Guid.NewGuid():N}", "Integration test property", _owner.Id, ListingType.ForRent);
            property.AdditionalCosts = 120m;
            property.Deposit = 500m;
            property.Floor = 2;
            property.AvailableFrom = DateTime.UtcNow.Date.AddDays(10);
            db.Properties.Add(property);
            await db.SaveChangesAsync();
            return property.Id;
        });
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private Task<HttpResponseMessage> Put(object body)
        => _factory.AuthedClient(_owner.AccessToken).PutAsJsonAsync($"/api/properties/{_propertyId}", body);

    private Task<Property> LoadAsync() => _factory.InScopeAsync(async services =>
        await services.GetRequiredService<AppDbContext>().Properties.AsNoTracking().SingleAsync(p => p.Id == _propertyId));

    [Fact]
    public async Task Null_keeps_and_ClearFields_empties()
    {
        var keep = await Put(new { additionalCosts = (decimal?)null, availableFrom = (DateTime?)null });
        Assert.True(keep.IsSuccessStatusCode, await keep.Content.ReadAsStringAsync());
        var kept = await LoadAsync();
        Assert.Equal(120m, kept.AdditionalCosts);
        Assert.NotNull(kept.AvailableFrom);

        var clear = await Put(new { clearFields = new[] { "additionalCosts", "availableFrom" } });
        Assert.True(clear.IsSuccessStatusCode, await clear.Content.ReadAsStringAsync());
        var cleared = await LoadAsync();
        Assert.Null(cleared.AdditionalCosts);
        Assert.Null(cleared.AvailableFrom);
        Assert.Equal(500m, cleared.Deposit);
        Assert.Equal(2, cleared.Floor);
    }

    [Fact]
    public async Task An_unknown_name_is_422_and_changes_nothing()
    {
        var response = await Put(new { clearFields = new[] { "coldRent" }, deposit = 900m });
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("ClearFields", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(500m, (await LoadAsync()).Deposit);
    }
}
