using System.Data;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using HudhudNestApi.Application.Auth.Models;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.DTOs;
using HudhudNestApi.Application.Properties.DTOs;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Infrastructure.Identity.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Repositories;
using HudhudNestApi.Integration.Tests.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Listings;

/// <summary>
/// R-04: the public geo-search must filter, order and measure from "PublicGeoLocation" (the centre of the public grid cell
/// for a hidden listing), never from the exact point. The attack tests below repeat the search from a dense grid of
/// centres and radii and compare what an attacker could observe; a listing moved inside its cell must be invisible.
/// </summary>
[Collection("AuthPostgres")]
[Trait("Category", "Integration")]
[Trait("Feature", "Listings")]
public sealed class PublicGeoLocationPrivacyTests : IAsyncLifetime
{
    private readonly PostgresAuthTestFactory _factory = new();
    private readonly string _marker = $"pg{Guid.NewGuid():N}"[..12];
    private Guid _ownerId;
    private Guid _agencyId;

    public async Task InitializeAsync()
    {
        await _factory.PrepareDatabaseAsync();
        _ownerId = (await _factory.SeedUserAsync($"{_marker}@test.local")).UserAccountId;

        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var office = Agency.Create($"Office {_marker}", $"off-{_marker}", _ownerId, "SY", DateTime.UtcNow);
        db.Agencies.Add(office);
        await db.SaveChangesAsync();
        _agencyId = office.Id;
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    // -- helpers ---------------------------------------------------------------------------

    private async Task<Guid> AddAsync(string title, decimal? lat, decimal? lng, bool office = false, bool hide = false)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var p = Property.Create(title, "وصف كافٍ للإعلان", _ownerId, ListingType.ForSale, currencyCode: "USD");
        p.PurchasePrice = 50_000m;
        p.Street = "Main street 1";
        p.Latitude = lat;
        p.Longitude = lng;
        p.HideExactLocation = hide;
        if (office) p.SetAgency(_agencyId);
        db.Properties.Add(p);
        await db.SaveChangesAsync();
        return p.Id;
    }

    private async Task MoveAsync(Guid id, decimal lat, decimal lng)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Properties.Where(p => p.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.Latitude, lat)
            .SetProperty(p => p.Longitude, lng));
    }

    private async Task<T?> ScalarAsync<T>(string sql, params (string Name, object Value)[] args)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open) await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in args)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
        var result = await command.ExecuteScalarAsync();
        if (result is null or DBNull) return default;
        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return (T)Convert.ChangeType(result, target, CultureInfo.InvariantCulture);
    }

    private async Task<(decimal? Lat, decimal? Lng)> PublicPointAsync(Guid id)
    {
        var lat = await ScalarAsync<decimal?>(
            "SELECT ST_Y(\"PublicGeoLocation\"::geometry)::numeric FROM \"Properties\" WHERE \"Id\" = @id", ("id", id));
        var lng = await ScalarAsync<decimal?>(
            "SELECT ST_X(\"PublicGeoLocation\"::geometry)::numeric FROM \"Properties\" WHERE \"Id\" = @id", ("id", id));
        return (lat is { } a ? decimal.Round(a, 6) : null, lng is { } o ? decimal.Round(o, 6) : null);
    }

    private async Task<IReadOnlyList<GeoPropertySearchResultDto>> SearchAsync(
        decimal lat, decimal lng, decimal radiusKm, int pageSize = 50, int page = 1)
    {
        var result = await SearchPagedAsync(lat, lng, radiusKm, pageSize, page);
        return result.Items;
    }

    private async Task<PagedResult<GeoPropertySearchResultDto>> SearchPagedAsync(
        decimal lat, decimal lng, decimal radiusKm, int pageSize = 50, int page = 1)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var repository = new PropertyGeoSearchRepository(
            scope.ServiceProvider.GetRequiredService<AppDbContext>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<PropertyGeoSearchRepository>.Instance,
            new Microsoft.AspNetCore.Http.HttpContextAccessor());
        return await repository.SearchNearbyAsync(new GeoPropertySearchRequestDto
        {
            Latitude = lat,
            Longitude = lng,
            RadiusKm = radiusKm,
            OwnerId = _ownerId,
            Page = page,
            PageSize = pageSize
        });
    }

    // -- 1. the column follows the public policy exactly -----------------------------------

    public static TheoryData<decimal, decimal> Coordinates => new()
    {
        { 34.8004m, 34.9004m }, { 34.805m, 34.905m }, { 34.8049m, 34.9049m }, { 34.8m, 34.9m },
        { -33.9999m, -70.0001m }, { -0.0001m, -0.0001m }, { 0m, 0m }, { 0.005m, 0.005m },
        { 89.999999m, 179.999999m }, { -89.999999m, -179.999999m }, { 33.512345m, 36.287654m }
    };

    [Theory(DisplayName = "PublicGeoLocation equals LocationPrivacy.Approximate for an individual listing and an office listing that hides its spot (R-04)")]
    [MemberData(nameof(Coordinates))]
    public async Task Column_MatchesTheDomainRule_ForHiddenListings(decimal lat, decimal lng)
    {
        var individual = await AddAsync($"{_marker} ind", lat, lng);
        var hiddenOffice = await AddAsync($"{_marker} off-hidden", lat, lng, office: true, hide: true);

        foreach (var id in new[] { individual, hiddenOffice })
        {
            var (pLat, pLng) = await PublicPointAsync(id);
            Assert.Equal(LocationPrivacy.Approximate(lat), pLat);
            Assert.Equal(LocationPrivacy.Approximate(lng), pLng);
        }
    }

    [Theory(DisplayName = "PublicGeoLocation keeps the stored point for an office listing that shows its exact spot (R-04)")]
    [MemberData(nameof(Coordinates))]
    public async Task Column_KeepsTheExactPoint_ForShownOfficeListings(decimal lat, decimal lng)
    {
        var id = await AddAsync($"{_marker} off-exact", lat, lng, office: true, hide: false);
        var (pLat, pLng) = await PublicPointAsync(id);
        Assert.Equal(lat, pLat);
        Assert.Equal(lng, pLng);
    }

    [Fact(DisplayName = "PublicGeoLocation is NULL without coordinates and such a listing is not found by geo-search (R-04)")]
    public async Task Column_IsNull_WithoutCoordinates()
    {
        var id = await AddAsync($"{_marker} none", null, null);
        await AddAsync($"{_marker} half", 34.8m, null);
        Assert.Null((await PublicPointAsync(id)).Lat);
        Assert.Empty(await SearchAsync(34.8m, 34.9m, 100));
    }

    [Fact(DisplayName = "Changing the coordinates, the office or the hide flag recomputes PublicGeoLocation; the original data is untouched (R-04)")]
    public async Task Column_Recomputes_AndOriginalDataIsUntouched()
    {
        var id = await AddAsync($"{_marker} move", 34.8004m, 34.9004m, office: true, hide: false);

        // Shown office listing: exact point.
        Assert.Equal((34.8004m, 34.9004m), await PublicPointAsync(id));

        // The office hides the spot: cell centre.
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Properties.Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.HideExactLocation, true));
        }
        Assert.Equal((34.8025m, 34.9025m), await PublicPointAsync(id));

        // New coordinates in another cell.
        await MoveAsync(id, 34.8201m, 34.9199m);
        Assert.Equal((34.8225m, 34.9175m), await PublicPointAsync(id));

        // The office is removed (the FK sets AgencyId to NULL): the listing becomes an individual one and stays hidden.
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Properties.Where(p => p.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.HideExactLocation, false)
                .SetProperty(p => p.AgencyId, (Guid?)null));
        }
        Assert.Equal((34.8225m, 34.9175m), await PublicPointAsync(id));

        // The original columns are exactly what was stored, and the exact geography column still follows them.
        var stored = await ScalarAsync<decimal>("SELECT \"Latitude\" FROM \"Properties\" WHERE \"Id\" = @id", ("id", id));
        Assert.Equal(34.8201m, stored);
        var exactLat = await ScalarAsync<double>(
            "SELECT ST_Y(\"GeoLocation\"::geometry) FROM \"Properties\" WHERE \"Id\" = @id", ("id", id));
        var exactLng = await ScalarAsync<double>(
            "SELECT ST_X(\"GeoLocation\"::geometry) FROM \"Properties\" WHERE \"Id\" = @id", ("id", id));
        Assert.Equal(34.8201d, exactLat, 6);
        Assert.Equal(34.9199d, exactLng, 6);
    }

    // -- 2. the search uses the public point -----------------------------------------------

    [Fact(DisplayName = "Attack: a hidden listing moved inside its public cell is indistinguishable from every search centre and radius (R-04)")]
    public async Task Attack_MovingWithinTheCell_ChangesNothingObservable()
    {
        // Two hidden listings: A moves inside one cell, C stays put so the rank/ordering is observed as well.
        var a = await AddAsync($"{_marker} A", 34.8004m, 34.9004m);
        await AddAsync($"{_marker} C", 34.8130m, 34.9130m);

        decimal[] radii = [0.5m, 1m, 2m];
        var probes = new List<(decimal Lat, decimal Lng)>();
        for (var i = 0; i <= 10; i++)
            for (var j = 0; j <= 10; j++)
                probes.Add((34.790m + i * 0.0025m, 34.890m + j * 0.0025m));

        async Task<List<string>> ObserveAsync()
        {
            var seen = new List<string>();
            foreach (var radius in radii)
                foreach (var (lat, lng) in probes)
                {
                    var page = await SearchPagedAsync(lat, lng, radius);
                    seen.Add($"{lat}|{lng}|{radius}|total={page.TotalCount}|" + string.Join(",",
                        page.Items.Select(i => $"{i.Title[(_marker.Length + 1)..]}@{i.DistanceMeters:0}")));
                }
            return seen;
        }

        // Where the exact point sits, and what a probe would learn from the exact column (the old behaviour).
        async Task<string> ExactMembershipAsync() =>
            await ScalarAsync<string>(@"
                SELECT string_agg(CASE WHEN ST_DWithin(p.""GeoLocation"", ST_SetSRID(ST_MakePoint(q.lng, q.lat), 4326)::geography, q.rad)
                                       THEN '1' ELSE '0' END, '' ORDER BY q.ord)
                FROM unnest(@lats::double precision[], @lngs::double precision[], @rads::double precision[])
                     WITH ORDINALITY AS q(lat, lng, rad, ord)
                JOIN ""Properties"" p ON p.""Id"" = @id",
                ("lats", radii.SelectMany(_ => probes).Select(p => (double)p.Lat).ToArray()),
                ("lngs", radii.SelectMany(_ => probes).Select(p => (double)p.Lng).ToArray()),
                ("rads", radii.SelectMany(r => probes.Select(_ => (double)r * 1000d)).ToArray()),
                ("id", a)) ?? string.Empty;

        var before = await ObserveAsync();
        var exactBefore = await ExactMembershipAsync();

        // Move A to the opposite corner of the same cell [34.800, 34.805) x [34.900, 34.905).
        await MoveAsync(a, 34.8049m, 34.9049m);
        Assert.Equal((34.8025m, 34.9025m), await PublicPointAsync(a));

        var after = await ObserveAsync();
        var exactAfter = await ExactMembershipAsync();

        // The test has power: the exact column WOULD have told the two positions apart (that is the leak being closed).
        Assert.NotEqual(exactBefore, exactAfter);
        Assert.Equal(exactBefore.Length, exactAfter.Length);

        // The public observations are identical, probe for probe: appearance, total, rank and displayed distance.
        Assert.Equal(before.Count, after.Count);
        for (var i = 0; i < before.Count; i++)
            Assert.Equal(before[i], after[i]);
    }

    [Fact(DisplayName = "Ordering and paging use the public point, not the exact one (R-04)")]
    public async Task Ordering_UsesThePublicPoint()
    {
        // Probe P = (34.80, 34.90).
        // X exact ~2880 m away (cell centre ~2968 m); Y exact ~2889 m away (cell centre ~2646 m).
        // By exact distance X comes first; by public distance Y does. The public order must be [Y, X].
        await AddAsync($"{_marker} X", 34.8201m, 34.9199m);
        await AddAsync($"{_marker} Y", 34.8096m, 34.8706m);

        var all = await SearchAsync(34.80m, 34.90m, 5);
        Assert.Equal([$"{_marker} Y", $"{_marker} X"], all.Select(i => i.Title).ToArray());

        var firstPage = await SearchAsync(34.80m, 34.90m, 5, pageSize: 1, page: 1);
        Assert.Equal($"{_marker} Y", Assert.Single(firstPage).Title);
        var secondPage = await SearchAsync(34.80m, 34.90m, 5, pageSize: 1, page: 2);
        Assert.Equal($"{_marker} X", Assert.Single(secondPage).Title);
    }

    [Fact(DisplayName = "Listings that share a public cell tie on distance; paging through them returns each one exactly once, newest first (R-04)")]
    public async Task Paging_IsStable_WhenManyListingsShareOnePublicPoint()
    {
        // Seven hidden listings inside ONE cell [34.800, 34.805) x [34.900, 34.905): same public point, same distance.
        var cellMembers = new List<string>();
        for (var i = 0; i < 7; i++)
        {
            var title = $"{_marker} tie{i}";
            await AddAsync(title, 34.8001m + i * 0.0006m, 34.9001m + i * 0.0006m);
            cellMembers.Add(title);
            await Task.Delay(15);   // distinct CreatedAt: the tie is broken by newest first, then id
        }
        // Two nearer-by-public-point listings and one farther, to cross the page boundaries.
        await AddAsync($"{_marker} near1", 34.8011m, 34.8961m);
        await AddAsync($"{_marker} far1", 34.8301m, 34.9301m);

        var everything = await SearchAsync(34.80m, 34.90m, 10, pageSize: 50);
        var expected = everything.Select(i => i.Title).ToArray();
        Assert.Equal(9, expected.Length);

        foreach (var pageSize in new[] { 1, 2, 3, 4 })
        {
            var paged = new List<string>();
            for (var page = 1; page <= 9; page++)
                paged.AddRange((await SearchAsync(34.80m, 34.90m, 10, pageSize, page)).Select(i => i.Title));
            Assert.Equal(expected, paged);
        }

        // The members of the tied cell come newest first (their only order, since the public cannot tell them apart).
        var tied = everything.Where(i => cellMembers.Contains(i.Title)).Select(i => i.Title).ToArray();
        Assert.Equal(cellMembers.AsEnumerable().Reverse().ToArray(), tied);
    }

    [Fact(DisplayName = "A tie group larger than the read window is still paged without repeats or gaps (R-04)")]
    public async Task Paging_IsStable_WhenTheTieGroupIsLargerThanTheWindow()
    {
        // 70 hidden listings in one cell: more than pageSize (2) + the 64 extra rows read, so the first read cannot see
        // the whole tie group and the repository must widen its window.
        var titles = new List<string>();
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            for (var i = 0; i < 70; i++)
            {
                var title = $"{_marker} big{i:D2}";
                var p = Property.Create(title, "وصف كافٍ للإعلان", _ownerId, ListingType.ForSale, currencyCode: "USD");
                p.PurchasePrice = 50_000m;
                p.Latitude = 34.8001m + (i % 10) * 0.0004m;
                p.Longitude = 34.9001m + (i / 10) * 0.0004m;
                db.Properties.Add(p);
                titles.Add(title);
            }
            await db.SaveChangesAsync();
        }

        var all = await SearchAsync(34.80m, 34.90m, 10, pageSize: 100);
        Assert.Equal(70, all.Count);

        var paged = new List<string>();
        for (var page = 1; page <= 35; page++)
            paged.AddRange((await SearchAsync(34.80m, 34.90m, 10, pageSize: 2, page)).Select(i => i.Title));

        Assert.Equal(70, paged.Count);
        Assert.Equal(70, paged.Distinct().Count());
        Assert.Equal(all.Select(i => i.Title).ToArray(), paged.ToArray());
    }

    [Fact(DisplayName = "The displayed distance is measured to the public point and does not depend on the exact one (R-04)")]
    public async Task DisplayedDistance_DoesNotDependOnTheExactPoint()
    {
        var id = await AddAsync($"{_marker} d", 34.8004m, 34.9004m);
        var first = Assert.Single(await SearchAsync(34.70m, 34.90m, 20));

        await MoveAsync(id, 34.8049m, 34.9049m);
        var second = Assert.Single(await SearchAsync(34.70m, 34.90m, 20));

        Assert.Equal(first.DistanceMeters, second.DistanceMeters);
        Assert.Equal(first.Latitude, second.Latitude);
        Assert.Equal(first.Longitude, second.Longitude);
        Assert.True(second.IsLocationApproximate);
        Assert.Equal(string.Empty, second.Street);
    }

    [Fact(DisplayName = "An office listing that shows its exact spot keeps exact filtering, distance and coordinates (R-04)")]
    public async Task ShownOfficeListing_KeepsExactBehaviour()
    {
        await AddAsync($"{_marker} exact", 34.8004m, 34.9004m, office: true, hide: false);

        var exactMeters = await ScalarAsync<double>(
            "SELECT ST_Distance(\"GeoLocation\", ST_SetSRID(ST_MakePoint(34.9, 34.7), 4326)::geography) FROM \"Properties\" WHERE \"Title\" = @t",
            ("t", $"{_marker} exact"));

        // The radius decides exactly at the stored point: 1 m under excludes, 1 m over includes.
        Assert.Empty(await SearchAsync(34.70m, 34.90m, (decimal)((exactMeters - 1d) / 1000d)));
        var found = Assert.Single(await SearchAsync(34.70m, 34.90m, (decimal)((exactMeters + 1d) / 1000d)));

        Assert.False(found.IsLocationApproximate);
        Assert.Equal(34.8004m, found.Latitude);
        Assert.Equal(34.9004m, found.Longitude);
        Assert.Equal("Main street 1", found.Street);
        Assert.Equal(exactMeters, found.DistanceMeters, 0);
    }

    // -- 3. owner path and regression --------------------------------------------------------

    [Fact(DisplayName = "The owner still sees the exact coordinates of a hidden listing on the authorised path (R-04)")]
    public async Task Owner_SeesExactCoordinates()
    {
        var id = await AddAsync($"{_marker} own", 34.8004m, 34.9004m);

        string token;
        await using (var scope = _factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var tokens = scope.ServiceProvider.GetRequiredService<ITokenService>();
            var user = await users.FindByIdAsync(_ownerId.ToString()) ?? throw new InvalidOperationException("user");
            var roles = await users.GetRolesAsync(user);
            token = tokens.GenerateAccessToken(new AccessTokenSubject(user.Id, user.Email, user.UserName, user.SecurityStamp), roles.ToArray());
        }

        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await client.GetAsync($"/api/properties/{id}/manage");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        var manage = JsonDocument.Parse(body).RootElement;
        Assert.Equal(34.8004m, manage.GetProperty("latitude").GetDecimal());
        Assert.Equal(34.9004m, manage.GetProperty("longitude").GetDecimal());

        // The public search of the same listing is approximate.
        var publicItem = Assert.Single(await SearchAsync(34.80m, 34.90m, 5));
        Assert.Equal(34.8025m, publicItem.Latitude);
    }

    [Fact(DisplayName = "The geo-search response shape carries no exact point and no new field (R-04)")]
    public async Task Response_HasNoNewFields()
    {
        await AddAsync($"{_marker} shape", 34.8004m, 34.9004m);
        var response = await _factory.CreateClient().GetAsync(
            $"/api/properties/geo-search?latitude=34.80&longitude=34.90&radiusKm=5&ownerId={_ownerId}");
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("PublicGeoLocation", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("34.8004", body);
        Assert.DoesNotContain("34.9004", body);
    }
}
