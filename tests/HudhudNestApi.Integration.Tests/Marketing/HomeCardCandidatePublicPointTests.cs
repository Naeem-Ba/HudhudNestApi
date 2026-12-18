using System.Data;
using HudhudNestApi.Application.Marketing.HomeCards;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Infrastructure.Marketing;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Marketing;

/// <summary>
/// R-04 on the home carousel: the distance that ranks and selects the cards, and the fallback centre of an area, are built
/// from the PUBLIC point of a listing (the cell centre when its exact spot is hidden), never from the stored point.
/// </summary>
[Collection("AuthPostgres")]
[Trait("Category", "Integration")]
[Trait("Feature", "HomeCards")]
public sealed class HomeCardCandidatePublicPointTests : IAsyncLifetime
{
    private readonly PostgresAuthTestFactory _factory = new();
    private readonly string _marker = $"hc{Guid.NewGuid():N}"[..12];
    private Guid _ownerId;

    public async Task InitializeAsync()
    {
        await _factory.PrepareDatabaseAsync();
        _ownerId = (await _factory.SeedUserAsync($"{_marker}@test.local")).UserAccountId;
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private async Task<int> NewGovernorateAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open) await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO "Governorates" ("NameAr", "NameEn", "CountryCode", "SortOrder", "IsActive")
            VALUES ('محافظة اختبار', @name, 'SY', 9999, TRUE) RETURNING "Id"
            """;
        var parameter = command.CreateParameter();
        parameter.ParameterName = "name";
        parameter.Value = $"R04 {_marker}";
        command.Parameters.Add(parameter);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    private async Task<Guid> AddAsync(string title, decimal lat, decimal lng, int? governorateId = null)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var p = Property.Create(title, "وصف كافٍ للإعلان", _ownerId, ListingType.ForSale, currencyCode: "USD");
        p.PurchasePrice = 50_000m;
        p.Latitude = lat;
        p.Longitude = lng;
        p.GovernorateId = governorateId;
        db.Properties.Add(p);
        await db.SaveChangesAsync();
        return p.Id;
    }

    private async Task MoveAsync(Guid id, decimal lat, decimal lng)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Properties.Where(p => p.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.Latitude, lat).SetProperty(p => p.Longitude, lng));
    }

    private HomeCardCandidateReader Reader(IServiceScope scope) =>
        new(scope.ServiceProvider.GetRequiredService<AppDbContext>(), new MemoryCache(new MemoryCacheOptions()));

    [Fact(DisplayName = "The candidate distance of a hidden listing is the same wherever it sits inside its public cell (R-04)")]
    public async Task CandidateDistance_DoesNotDependOnTheExactPoint()
    {
        // An empty sea box: only this test's listing is near the centre.
        var lat0 = -45m - Random.Shared.Next(0, 4);
        var lng0 = -25m - Random.Shared.Next(0, 4);
        var id = await AddAsync($"{_marker} hidden", lat0 + 0.0004m, lng0 + 0.0004m);

        async Task<double?> DistanceAsync()
        {
            await using var scope = _factory.Services.CreateAsyncScope();
            var rows = await Reader(scope).ReadAsync(
                new HomeInterest(HomeInterestSource.DeviceLocation, HomeArea.None, HomeCriteria.None),
                ((double)lat0 - 0.1, (double)lng0), 20);
            return rows.Single(r => r.Id == id).DistanceMeters;
        }

        var first = await DistanceAsync();
        await MoveAsync(id, lat0 + 0.0049m, lng0 + 0.0049m);   // other end of the same 0.005 degree cell
        var second = await DistanceAsync();

        Assert.NotNull(first);
        Assert.Equal(first, second);
    }

    [Fact(DisplayName = "The fallback centre of an area is the average of PUBLIC points, not of exact ones (R-04)")]
    public async Task AreaCentre_IsBuiltFromPublicPoints()
    {
        var governorate = await NewGovernorateAsync();
        var id = await AddAsync($"{_marker} only", 34.8004m, 34.9004m, governorate);

        async Task<(double Latitude, double Longitude)> CentreAsync()
        {
            await using var scope = _factory.Services.CreateAsyncScope();
            var centre = await Reader(scope).ResolveCenterAsync(new HomeArea(GovernorateId: governorate));
            return Assert.NotNull(centre);
        }

        var first = await CentreAsync();
        Assert.Equal(34.8025d, first.Latitude, 6);
        Assert.Equal(34.9025d, first.Longitude, 6);

        await MoveAsync(id, 34.8049m, 34.9049m);
        Assert.Equal(first, await CentreAsync());
    }
}
