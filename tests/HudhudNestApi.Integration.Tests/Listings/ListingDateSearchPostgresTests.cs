using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Listings.DTOs;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Repositories;
using HudhudNestApi.Integration.Tests.Auth;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Listings;

/// <summary>
/// The date filter and date ordering (listing dates, 2026-12-02) against a real PostgreSQL: windows on the
/// publication date and on the activity date (renewal, else publication), combined with the other filters, the
/// nearby search, paging and equal dates. Listings are told apart by their owner.
/// </summary>
[Collection("AuthPostgres")]
[Trait("Category", "Integration")]
[Trait("Feature", "Listings")]
public sealed class ListingDateSearchPostgresTests : IAsyncLifetime
{
    private readonly PostgresAuthTestFactory _factory = new();
    private readonly string _marker = $"ld{Guid.NewGuid():N}";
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

    private async Task<Guid> AddAsync(
        string title, DateTime? published, DateTime? renewed = null, DateTime? created = null,
        int rooms = 3, ListingType type = ListingType.ForSale, decimal? lat = null, decimal? lng = null, decimal price = 1000m)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var property = Property.Create(title, "وصف كافٍ للإعلان", _ownerId, type);
        property.Rooms = rooms;
        if (type == ListingType.ForRent) property.ColdRent = price; else property.PurchasePrice = price;
        property.ExpiresAt = DateTime.UtcNow.AddDays(20);
        if (lat is { } la && lng is { } lo) { property.Latitude = la; property.Longitude = lo; }
        db.Properties.Add(property);
        await db.SaveChangesAsync();

        // The dates are private-set on purpose; the test writes them straight into the row.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""UPDATE "Properties" SET "PublishedAt" = {published}, "RenewedAt" = {renewed}, "CreatedAt" = {created ?? published ?? DateTime.UtcNow.AddDays(-400)} WHERE "Id" = {property.Id}""");
        return property.Id;
    }

    private async Task<string[]> TitlesAsync(PropertyFilterDto filter, int pageSize = 100, int page = 1)
    {
        filter.OwnerId = _ownerId;
        filter.PageSize = pageSize;
        filter.Page = page;
        await using var scope = _factory.Services.CreateAsyncScope();
        var result = await new PropertyRepository(scope.ServiceProvider.GetRequiredService<AppDbContext>())
            .GetPagedAsync(filter, CancellationToken.None);
        return result.Items.Select(p => p.Title).ToArray();
    }

    private static DateTime Ago(double days) => DateTime.UtcNow.AddDays(-days);

    private async Task SeedWindowsAsync()
    {
        await AddAsync("new-today", Ago(0.1));                              // published 2.4 h ago
        await AddAsync("pub-3d", Ago(3));
        await AddAsync("pub-20d", Ago(20));
        await AddAsync("pub-60d", Ago(60));
        await AddAsync("old-pub-renewed-1d", Ago(200), renewed: Ago(0.9));  // published long ago, renewed 21.6 h ago
        await AddAsync("old-pub-renewed-50d", Ago(200), renewed: Ago(50));
        await AddAsync("no-dates-legacy", published: null, created: Ago(10)); // old row: no PublishedAt, falls back to CreatedAt
    }

    [Theory(DisplayName = "Activity window: last renewal, else publication")]
    [InlineData("24h", new[] { "new-today", "old-pub-renewed-1d" })]
    [InlineData("7d", new[] { "new-today", "old-pub-renewed-1d", "pub-3d" })]
    [InlineData("30d", new[] { "new-today", "old-pub-renewed-1d", "pub-3d", "no-dates-legacy", "pub-20d" })]
    [InlineData("90d", new[] { "new-today", "old-pub-renewed-1d", "pub-3d", "no-dates-legacy", "pub-20d", "old-pub-renewed-50d", "pub-60d" })]
    public async Task ActivityWindow(string preset, string[] expected)
    {
        await SeedWindowsAsync();

        var titles = await TitlesAsync(new PropertyFilterDto { DatePreset = preset, DateBasis = "activity", SortBy = "Date", SortDescending = true });

        Assert.Equal(expected, titles); // also proves the newest-first order of the key
    }

    [Fact(DisplayName = "Published window ignores renewals: a renewed old listing is not 'recently published'")]
    public async Task PublishedWindow_IgnoresRenewals()
    {
        await SeedWindowsAsync();

        var titles = await TitlesAsync(new PropertyFilterDto { DatePreset = "7d", DateBasis = "published", SortBy = "Date" });

        Assert.Equal(["new-today", "pub-3d"], titles);
    }

    [Fact(DisplayName = "No date parameters: nothing is filtered and nothing is hidden")]
    public async Task NoDateFilter_ReturnsEverything()
    {
        await SeedWindowsAsync();

        Assert.Equal(7, (await TitlesAsync(new PropertyFilterDto())).Length);
        Assert.Equal(7, (await TitlesAsync(new PropertyFilterDto { DatePreset = "all" })).Length);
    }

    [Fact(DisplayName = "Custom range: From inclusive, To exclusive, either side open")]
    public async Task CustomRange()
    {
        await SeedWindowsAsync();

        var between = await TitlesAsync(new PropertyFilterDto
        {
            DatePreset = "custom",
            DateBasis = "published",
            DateFrom = Ago(25),
            DateTo = Ago(2),
            SortBy = "Date"
        });
        Assert.Equal(["pub-3d", "no-dates-legacy", "pub-20d"], between); // the legacy row counts from its creation date (10 days)

        var openEnd = await TitlesAsync(new PropertyFilterDto { DatePreset = "custom", DateBasis = "published", DateFrom = Ago(100), SortBy = "Date" });
        Assert.Equal(["new-today", "pub-3d", "no-dates-legacy", "pub-20d", "pub-60d"], openEnd.Except(["old-pub-renewed-1d", "old-pub-renewed-50d"]).ToArray());

        var openStart = await TitlesAsync(new PropertyFilterDto { DatePreset = "custom", DateBasis = "published", DateTo = Ago(100), SortBy = "Date" });
        Assert.Equal(["old-pub-renewed-1d", "old-pub-renewed-50d"], openStart.OrderBy(t => t, StringComparer.Ordinal).ToArray());
    }

    [Fact(DisplayName = "Oldest first and newest first follow the chosen date, ties broken by id")]
    public async Task SortDirections_AndEqualDates()
    {
        var same = Ago(5);
        var ids = new[]
        {
            await AddAsync("eq-1", same), await AddAsync("eq-2", same), await AddAsync("eq-3", same), await AddAsync("eq-4", same)
        };

        var newest = await TitlesAsync(new PropertyFilterDto { SortBy = "Date", SortDescending = true });
        var oldest = await TitlesAsync(new PropertyFilterDto { SortBy = "Date", SortDescending = false });
        var expectedById = ids.OrderBy(i => i).Select(i => $"eq-{Array.IndexOf(ids, i) + 1}").ToArray();

        Assert.Equal(expectedById, newest); // equal dates: Id ascending, whichever way the dates run
        Assert.Equal(expectedById, oldest);

        // paging over equal dates never repeats or loses a row
        var seen = new List<string>();
        for (var page = 1; page <= 4; page++)
            seen.AddRange(await TitlesAsync(new PropertyFilterDto { SortBy = "Date" }, pageSize: 1, page: page));
        Assert.Equal(expectedById, seen);
    }

    [Fact(DisplayName = "Oldest first is really oldest first, on the activity date")]
    public async Task OldestFirst_UsesActivityDate()
    {
        await SeedWindowsAsync();

        var titles = await TitlesAsync(new PropertyFilterDto { SortBy = "Date", SortDescending = false, DateBasis = "activity" });

        // old-pub-renewed rows count from the renewal, not from their 200-day-old publication
        Assert.Equal(["pub-60d", "old-pub-renewed-50d", "pub-20d", "no-dates-legacy", "pub-3d", "old-pub-renewed-1d", "new-today"], titles);
    }

    [Fact(DisplayName = "The default list (no sort) follows the activity date inside its tiers")]
    public async Task DefaultList_RisesWithRenewal()
    {
        await AddAsync("a-old", Ago(40));
        await AddAsync("b-mid", Ago(10));
        await AddAsync("c-renewed", Ago(100), renewed: Ago(1));

        var titles = await TitlesAsync(new PropertyFilterDto());

        Assert.Equal(["c-renewed", "b-mid", "a-old"], titles);
    }

    [Fact(DisplayName = "The date filter combines with the other filters instead of replacing them")]
    public async Task CombinesWithOtherFilters()
    {
        await AddAsync("two-rooms-new", Ago(1), rooms: 2);
        await AddAsync("five-rooms-new", Ago(1), rooms: 5);
        await AddAsync("five-rooms-old", Ago(60), rooms: 5);
        await AddAsync("rent-new", Ago(1), rooms: 5, type: ListingType.ForRent);

        var titles = await TitlesAsync(new PropertyFilterDto
        {
            DatePreset = "7d",
            MinRooms = 4,
            ListingType = ListingType.ForSale,
            SortBy = "Date"
        });

        Assert.Equal(["five-rooms-new"], titles);
    }

    [Fact(DisplayName = "Price sort still works next to a date window")]
    public async Task PriceSort_WithDateWindow()
    {
        await AddAsync("cheap-new", Ago(1), price: 100m);
        await AddAsync("dear-new", Ago(2), price: 900m);
        await AddAsync("cheap-old", Ago(80), price: 50m);

        var titles = await TitlesAsync(new PropertyFilterDto
        {
            DatePreset = "7d",
            ListingType = ListingType.ForSale,
            SortBy = "Price",
            SortDescending = false,
            CurrencyCode = "USD"
        });

        Assert.Equal(["cheap-new", "dear-new"], titles);
    }

    [Fact(DisplayName = "Nearby search honours the date window and the date basis, still nearest first")]
    public async Task Nearby_WithDateWindow()
    {
        const decimal lat = 34.80m, lng = 36.10m;
        await AddAsync("geo-near-old", Ago(60), lat: lat, lng: lng);
        await AddAsync("geo-far-new", Ago(1), lat: lat + 0.02m, lng: lng);
        await AddAsync("geo-near-renewed", Ago(200), renewed: Ago(2), lat: lat + 0.001m, lng: lng);

        async Task<string[]> Nearby(string? preset, string? basis)
        {
            await using var scope = _factory.Services.CreateAsyncScope();
            var repository = new PropertyGeoSearchRepository(
                scope.ServiceProvider.GetRequiredService<AppDbContext>(),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<PropertyGeoSearchRepository>.Instance,
                new Microsoft.AspNetCore.Http.HttpContextAccessor());
            var result = await repository.SearchNearbyAsync(new GeoPropertySearchRequestDto
            {
                Latitude = lat,
                Longitude = lng,
                RadiusKm = 10,
                PageSize = 50,
                OwnerId = _ownerId,
                DatePreset = preset,
                DateBasis = basis
            });
            return result.Items.Select(i => i.Title).ToArray();
        }

        Assert.Equal(["geo-near-old", "geo-near-renewed", "geo-far-new"], await Nearby(null, null));
        Assert.Equal(["geo-near-renewed", "geo-far-new"], await Nearby("7d", "activity"));
        Assert.Equal(["geo-far-new"], await Nearby("7d", "published"));
    }
}
