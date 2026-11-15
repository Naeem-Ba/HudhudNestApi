using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Repositories;
using HudhudNestApi.Integration.Tests.Auth;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Listings;

/// <summary>
/// The floor filter against a real PostgreSQL: one floor, a range, the highest / lowest available floor, listings
/// with no floor on record, the combination with the other filters, paging, the near-me search and the endpoint that
/// lists the floors that exist. Listings are told apart from other suites' data by their owner.
/// </summary>
[Collection("AuthPostgres")]
[Trait("Category", "Integration")]
[Trait("Feature", "Listings")]
public sealed class PropertyFloorFilterPostgresTests : IAsyncLifetime
{
    /// <summary>"Use the apartment type" for a listing that does not care (a real type id is never negative).</summary>
    private const int DefaultType = -1;

    private int Apartment { get; set; }
    private int Villa { get; set; }

    private readonly PostgresAuthTestFactory _factory = new();
    private readonly string _marker = $"fl{Guid.NewGuid():N}";
    private Guid _ownerId;

    public async Task InitializeAsync()
    {
        await _factory.PrepareDatabaseAsync();
        var owner = await _factory.SeedUserAsync($"{_marker}@test.local");
        _ownerId = owner.UserAccountId;

        // Two property types of this test's own (the shared database may hold none).
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var apartment = PropertyType.Create($"{_marker}-apt", "شقة", "Apartment", "Residential");
        var villa = PropertyType.Create($"{_marker}-villa", "فيلا", "Villa", "Residential");
        db.PropertyTypes.AddRange(apartment, villa);
        await db.SaveChangesAsync();
        Apartment = apartment.Id;
        Villa = villa.Id;
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    // -- helpers ---------------------------------------------------------------------------

    private async Task AddAsync(
        string title, int? floor, int? typeId = DefaultType, decimal? price = 50_000m, decimal? area = 100m,
        PropertyStatus status = PropertyStatus.Available, bool published = true,
        ListingType type = ListingType.ForSale, decimal? lat = null, decimal? lng = null)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var property = Property.Create(title, "وصف كافٍ للإعلان", _ownerId, type, currencyCode: "USD");
        property.Floor = floor;
        property.PropertyTypeId = typeId == DefaultType ? Apartment : typeId;
        property.Area = area;
        property.Status = status;
        if (!published) property.Unpublish();
        if (type == ListingType.ForRent) property.ColdRent = price; else property.PurchasePrice = price;
        if (lat is { } la && lng is { } lo) { property.Latitude = la; property.Longitude = lo; }
        db.Properties.Add(property);
        await db.SaveChangesAsync();
    }

    private async Task<PagedResult<Property>> ListAsync(PropertyFilterDto filter)
    {
        filter.OwnerId = _ownerId;
        filter.PageSize = Math.Max(filter.PageSize, 1) == 20 ? 100 : filter.PageSize;
        await using var scope = _factory.Services.CreateAsyncScope();
        return await new PropertyRepository(scope.ServiceProvider.GetRequiredService<AppDbContext>())
            .GetPagedAsync(filter, CancellationToken.None);
    }

    private async Task<string[]> TitlesAsync(PropertyFilterDto filter)
        => (await ListAsync(filter)).Items.Select(p => p.Title).OrderBy(t => t, StringComparer.Ordinal).ToArray();

    private async Task<JsonElement> GetJsonAsync(string url, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var client = _factory.CreateClient();
        var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{url}: expected {expected}, got {(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static string[] ApiTitles(JsonElement root) => root.GetProperty("items").EnumerateArray()
        .Select(i => i.GetProperty("title").GetString()!).OrderBy(t => t, StringComparer.Ordinal).ToArray();

    private static int[] FloorsOf(JsonElement root) => root.GetProperty("floors").EnumerateArray()
        .Select(f => f.GetProperty("floor").GetInt32()).ToArray();

    /// <summary>Ground, first, second and fifth floor, a 120th-floor tower, and two listings that never recorded a floor.</summary>
    private async Task SeedBuildingAsync()
    {
        await AddAsync("ground", 0);
        await AddAsync("first", 1);
        await AddAsync("second", 2);
        await AddAsync("fifth", 5);
        await AddAsync("tower", 120);
        await AddAsync("unknown-a", null);
        await AddAsync("unknown-b", null);
    }

    // -- one floor and ranges --------------------------------------------------------------

    [Fact(DisplayName = "Floor 0 returns the ground floor only: unknown floors are not the ground floor and floor 1 is not floor 0")]
    public async Task GroundFloor_IsNotUnknownAndNotTheFirstFloor()
    {
        await SeedBuildingAsync();

        Assert.Equal(["ground"], await TitlesAsync(new() { FloorFrom = 0, FloorTo = 0 }));
        Assert.Equal(["first"], await TitlesAsync(new() { FloorFrom = 1, FloorTo = 1 }));
        Assert.Equal(["fifth"], await TitlesAsync(new() { FloorFrom = 5, FloorTo = 5 }));
    }

    [Fact(DisplayName = "A floor above the 0-50 the screen offers still works: the filter follows the data (200 is the rule)")]
    public async Task FloorAboveFifty_IsFound()
    {
        await SeedBuildingAsync();

        Assert.Equal(["tower"], await TitlesAsync(new() { FloorFrom = 120, FloorTo = 120 }));
        Assert.Equal(["tower"], await TitlesAsync(new() { FloorFrom = 51 }));
    }

    [Fact(DisplayName = "Floor ranges 0-5, from-only and to-only never return a floor outside them, and never a listing without a floor")]
    public async Task Range_StaysInsideAndSkipsUnknown()
    {
        await SeedBuildingAsync();

        Assert.Equal(["fifth", "first", "ground", "second"], await TitlesAsync(new() { FloorFrom = 0, FloorTo = 5 }));
        Assert.Equal(["fifth", "first", "second", "tower"], await TitlesAsync(new() { FloorFrom = 1 }));
        Assert.Equal(["first", "ground"], await TitlesAsync(new() { FloorTo = 1 }));
        Assert.Equal(["second"], await TitlesAsync(new() { FloorFrom = 2, FloorTo = 4 }));
        Assert.Empty(await TitlesAsync(new() { FloorFrom = 3, FloorTo = 4 }));
    }

    [Fact(DisplayName = "Without a floor filter the listings with no floor are still listed")]
    public async Task NoFloorFilter_KeepsUnknownFloors()
    {
        await SeedBuildingAsync();

        var all = await TitlesAsync(new());

        Assert.Contains("unknown-a", all);
        Assert.Contains("unknown-b", all);
        Assert.Equal(7, all.Length);
    }

    // -- highest / lowest available --------------------------------------------------------

    [Fact(DisplayName = "Highest and lowest available floor are picked by the database among listings that have a floor")]
    public async Task HighestAndLowest_AmongKnownFloors()
    {
        await SeedBuildingAsync();

        Assert.Equal(["tower"], await TitlesAsync(new() { FloorMode = FloorMode.Highest }));
        // The lowest is the ground floor (0), found as a real 0, not as "no floor".
        Assert.Equal(["ground"], await TitlesAsync(new() { FloorMode = FloorMode.Lowest }));
    }

    [Fact(DisplayName = "Highest / lowest available floor follow the other filters and ignore listings that are not on the market")]
    public async Task HighestAndLowest_FollowOtherFilters()
    {
        await AddAsync("apt-3", 3, Apartment);
        await AddAsync("apt-8", 8, Apartment);
        await AddAsync("villa-0", 0, Villa);
        await AddAsync("villa-2", 2, Villa);
        await AddAsync("apt-9-archived", 9, Apartment, status: PropertyStatus.Archived);
        await AddAsync("apt-10-draft", 10, Apartment, published: false);
        await AddAsync("apt-pricey", 20, Apartment, price: 900_000m);

        Assert.Equal(["apt-pricey"], await TitlesAsync(new() { FloorMode = FloorMode.Highest }));
        Assert.Equal(["apt-8"], await TitlesAsync(new() { FloorMode = FloorMode.Highest, PropertyTypeId = Apartment, MaxPrice = 100_000m }));
        Assert.Equal(["apt-3"], await TitlesAsync(new() { FloorMode = FloorMode.Lowest, PropertyTypeId = Apartment }));
        Assert.Equal(["villa-0"], await TitlesAsync(new() { FloorMode = FloorMode.Lowest, PropertyTypeId = Villa }));
        Assert.Equal(["villa-2"], await TitlesAsync(new() { FloorMode = FloorMode.Highest, PropertyTypeId = Villa }));
    }

    [Fact(DisplayName = "ApplyFilter alone (used by the saved-search matcher) also resolves highest / lowest in SQL")]
    public async Task ApplyFilter_Directly_ResolvesTheExtreme()
    {
        await SeedBuildingAsync();
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var highest = PropertyRepository.ApplyFilter(db.Properties, new PropertyFilterDto { OwnerId = _ownerId, FloorMode = FloorMode.Highest });
        var lowest = PropertyRepository.ApplyFilter(db.Properties, new PropertyFilterDto { OwnerId = _ownerId, FloorMode = FloorMode.Lowest });

        Assert.Equal(["tower"], highest.Select(p => p.Title).ToArray());
        Assert.Equal(["ground"], lowest.Select(p => p.Title).ToArray());
    }

    [Fact(DisplayName = "Highest available floor with every listing on the same floor returns all of them")]
    public async Task Highest_TiesAreAllReturned()
    {
        await AddAsync("a", 4);
        await AddAsync("b", 4);
        await AddAsync("c", 2);

        Assert.Equal(["a", "b"], await TitlesAsync(new() { FloorMode = FloorMode.Highest }));
    }

    [Fact(DisplayName = "Highest / lowest with no listing that has a floor returns an empty list, not the unknown ones")]
    public async Task HighestLowest_WithNoFloors_AreEmpty()
    {
        await AddAsync("unknown", null);

        Assert.Empty(await TitlesAsync(new() { FloorMode = FloorMode.Highest }));
        Assert.Empty(await TitlesAsync(new() { FloorMode = FloorMode.Lowest }));
    }

    // -- combination, paging ---------------------------------------------------------------

    [Fact(DisplayName = "The floor filter is ANDed with price, area and property type")]
    public async Task Floor_CombinesWithOtherFilters()
    {
        await AddAsync("match", 3, Apartment, price: 60_000m, area: 120m);
        await AddAsync("too-pricey", 3, Apartment, price: 500_000m, area: 120m);
        await AddAsync("too-small", 3, Apartment, price: 60_000m, area: 40m);
        await AddAsync("wrong-type", 3, Villa, price: 60_000m, area: 120m);
        await AddAsync("wrong-floor", 4, Apartment, price: 60_000m, area: 120m);

        var titles = await TitlesAsync(new()
        {
            FloorFrom = 3,
            FloorTo = 3,
            PropertyTypeId = Apartment,
            MaxPrice = 100_000m,
            MinArea = 100m
        });

        Assert.Equal(["match"], titles);
    }

    [Fact(DisplayName = "Paging a floor filter keeps total, order and pages consistent")]
    public async Task Floor_Paging_IsConsistent()
    {
        for (var i = 1; i <= 7; i++) await AddAsync($"f2-{i}", 2);
        await AddAsync("f3", 3);

        var p1 = await ListAsync(new() { FloorFrom = 2, FloorTo = 2, Page = 1, PageSize = 3 });
        var p2 = await ListAsync(new() { FloorFrom = 2, FloorTo = 2, Page = 2, PageSize = 3 });
        var p3 = await ListAsync(new() { FloorFrom = 2, FloorTo = 2, Page = 3, PageSize = 3 });

        Assert.Equal([7, 7, 7], [p1.TotalCount, p2.TotalCount, p3.TotalCount]);
        Assert.Equal([3, 3, 1], [p1.Items.Count, p2.Items.Count, p3.Items.Count]);
        var all = p1.Items.Concat(p2.Items).Concat(p3.Items).Select(p => p.Id).ToList();
        Assert.Equal(7, all.Distinct().Count());
        Assert.All(p1.Items.Concat(p2.Items).Concat(p3.Items), p => Assert.Equal(2, p.Floor));
    }

    // -- the API ---------------------------------------------------------------------------

    [Fact(DisplayName = "GET /api/properties?floorFrom&floorTo filters through the endpoint; floorMode picks the highest floor")]
    public async Task Api_FloorParameters_Work()
    {
        await SeedBuildingAsync();
        var owner = $"ownerId={_ownerId}&pageSize=100";

        Assert.Equal(["ground"], ApiTitles(await GetJsonAsync($"/api/properties?{owner}&floorFrom=0&floorTo=0")));
        Assert.Equal(["fifth", "first", "ground", "second"], ApiTitles(await GetJsonAsync($"/api/properties?{owner}&floorFrom=0&floorTo=5")));
        Assert.Equal(["tower"], ApiTitles(await GetJsonAsync($"/api/properties?{owner}&floorMode=highest")));
        Assert.Equal(["ground"], ApiTitles(await GetJsonAsync($"/api/properties?{owner}&floorMode=Lowest")));
    }

    [Theory(DisplayName = "Floor filters that can only be a mistake are refused with 422")]
    [InlineData("floorFrom=-1")]
    [InlineData("floorTo=-3")]
    [InlineData("floorFrom=201")]
    [InlineData("floorFrom=5&floorTo=2")]
    [InlineData("floorMode=highest&floorFrom=1")]
    [InlineData("floorMode=lowest&floorTo=1")]
    public async Task Api_InvalidFloorFilters_AreRefused(string query)
    {
        var root = await GetJsonAsync($"/api/properties?{query}", HttpStatusCode.UnprocessableEntity);
        Assert.True(root.TryGetProperty("errors", out _));

        await GetJsonAsync($"/api/properties/floors?{query}", HttpStatusCode.UnprocessableEntity);
    }

    [Fact(DisplayName = "An unknown floorMode value is refused (400/422), never read as a mode")]
    public async Task Api_UnknownFloorMode_IsRefused()
    {
        using var client = _factory.CreateClient();
        var response = await client.GetAsync("/api/properties?floorMode=middle");
        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity, $"got {(int)response.StatusCode}");
    }

    [Fact(DisplayName = "/api/properties/floors lists the distinct floors with counts, lowest first, never counting unknown floors")]
    public async Task AvailableFloors_ListsDistinctFloors()
    {
        await SeedBuildingAsync();
        await AddAsync("second-b", 2);

        var root = await GetJsonAsync($"/api/properties/floors?ownerId={_ownerId}");

        Assert.Equal(new[] { 0, 1, 2, 5, 120 }, FloorsOf(root));
        Assert.Equal(0, root.GetProperty("min").GetInt32());
        Assert.Equal(120, root.GetProperty("max").GetInt32());
        var counts = root.GetProperty("floors").EnumerateArray().ToDictionary(f => f.GetProperty("floor").GetInt32(), f => f.GetProperty("count").GetInt32());
        Assert.Equal(2, counts[2]);
        Assert.Equal(1, counts[0]);
        Assert.Equal(5, counts.Count);
    }

    [Fact(DisplayName = "The available floors follow property type, price and place filters, and ignore the floor filter itself")]
    public async Task AvailableFloors_FollowOtherFilters()
    {
        await AddAsync("apt-1", 1, Apartment);
        await AddAsync("apt-4", 4, Apartment);
        await AddAsync("villa-0", 0, Villa);
        await AddAsync("villa-2", 2, Villa);
        await AddAsync("apt-9-pricey", 9, Apartment, price: 900_000m);
        await AddAsync("apt-draft", 15, Apartment, published: false);
        var owner = $"ownerId={_ownerId}";

        Assert.Equal(new[] { 0, 1, 2, 4, 9 }, FloorsOf(await GetJsonAsync($"/api/properties/floors?{owner}")));
        Assert.Equal(new[] { 1, 4, 9 }, FloorsOf(await GetJsonAsync($"/api/properties/floors?{owner}&propertyTypeId={Apartment}")));
        Assert.Equal(new[] { 0, 2 }, FloorsOf(await GetJsonAsync($"/api/properties/floors?{owner}&propertyTypeId={Villa}")));
        Assert.Equal(new[] { 1, 4 }, FloorsOf(await GetJsonAsync($"/api/properties/floors?{owner}&propertyTypeId={Apartment}&maxPrice=100000")));

        // A floor already chosen must not shrink its own options (otherwise a choice could never be widened).
        Assert.Equal(new[] { 1, 4, 9 }, FloorsOf(await GetJsonAsync($"/api/properties/floors?{owner}&propertyTypeId={Apartment}&floorFrom=4&floorTo=4")));
    }

    [Fact(DisplayName = "No listing with a floor: the available floors answer an empty list with null min and max")]
    public async Task AvailableFloors_None()
    {
        await AddAsync("unknown", null);

        var root = await GetJsonAsync($"/api/properties/floors?ownerId={_ownerId}");

        Assert.Empty(root.GetProperty("floors").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("min").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("max").ValueKind);
    }

    [Fact(DisplayName = "Two different filters are never served each other's cached floors")]
    public async Task AvailableFloors_CacheKeysDiffer()
    {
        await AddAsync("apt-1", 1, Apartment);
        await AddAsync("villa-7", 7, Villa);
        var owner = $"ownerId={_ownerId}";

        var apartments = FloorsOf(await GetJsonAsync($"/api/properties/floors?{owner}&propertyTypeId={Apartment}"));
        var villas = FloorsOf(await GetJsonAsync($"/api/properties/floors?{owner}&propertyTypeId={Villa}"));

        Assert.Equal(new[] { 1 }, apartments);
        Assert.Equal(new[] { 7 }, villas);
    }

    // -- near me ---------------------------------------------------------------------------

    [Fact(DisplayName = "geo-search (near me) honours floorFrom/floorTo and skips listings with no floor")]
    public async Task Geo_HonoursFloorRange()
    {
        const decimal lat = 34.7m, lng = 34.8m;
        await AddAsync("g-ground", 0, lat: lat, lng: lng);
        await AddAsync("g-third", 3, lat: lat + 0.001m, lng: lng);
        await AddAsync("g-unknown", null, lat: lat, lng: lng + 0.001m);
        var center = $"latitude={lat}&longitude={lng}&radiusKm=2&pageSize=100&ownerId={_ownerId}";

        Assert.Equal(["g-ground", "g-third", "g-unknown"], ApiTitles(await GetJsonAsync($"/api/properties/geo-search?{center}")));
        Assert.Equal(["g-ground"], ApiTitles(await GetJsonAsync($"/api/properties/geo-search?{center}&floorFrom=0&floorTo=0")));
        Assert.Equal(["g-third"], ApiTitles(await GetJsonAsync($"/api/properties/geo-search?{center}&floorFrom=1")));
        await GetJsonAsync($"/api/properties/geo-search?{center}&floorFrom=4&floorTo=2", HttpStatusCode.UnprocessableEntity);
        await GetJsonAsync($"/api/properties/geo-search?{center}&floorFrom=-1", HttpStatusCode.UnprocessableEntity);
    }
}
