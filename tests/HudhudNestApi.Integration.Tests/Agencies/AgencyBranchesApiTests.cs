using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Persistence.Seeds;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Agencies;

/// <summary>
/// Office branches over real HTTP and real PostgreSQL + PostGIS: owner-only management (main branch rules, the
/// branch limit, no reach into another office's branches), the branches on the public page, "offices near me"
/// (radius, nearest-first order, distance, only listed offices), place filters and counts that see branches, and
/// the offices map.
/// </summary>
public sealed class AgencyBranchesApiTests : IAsyncLifetime
{
    // Damascus, around Umayyad Square. Office "near" is ~1 km away, "mid" ~5 km, "far" in Aleppo.
    private const decimal HereLat = 33.5138m, HereLng = 36.2765m;

    private readonly InvestmentApiTestFactory _factory = new();
    private readonly string _token = Guid.NewGuid().ToString("N")[..8];

    private SeededUser _ownerNear = null!;
    private SeededUser _ownerMid = null!;
    private SeededUser _ownerFar = null!;
    private SeededUser _ownerLapsed = null!;
    private SeededUser _stranger = null!;

    private Guid _near, _mid, _far, _lapsed;
    private Guid _farBranch;
    private int _govDamascus, _govOther, _districtDamascus, _districtOther;

    private HttpClient Anonymous => _factory.CreateClient();

    public async Task InitializeAsync()
    {
        await _factory.PrepareDatabaseAsync();
        await _factory.InScopeAsync(services => DatabaseSeeder.SeedAsync(services));
        await _factory.InScopeAsync(services => services.GetRequiredService<ICommonLookupService>().RefreshAllAsync());

        var admin = await _factory.SeedUserAsync("br-admin", RoleNames.Admin);
        _ownerNear = await _factory.SeedUserAsync("br-near");
        _ownerMid = await _factory.SeedUserAsync("br-mid");
        _ownerFar = await _factory.SeedUserAsync("br-far");
        _ownerLapsed = await _factory.SeedUserAsync("br-lapsed");
        _stranger = await _factory.SeedUserAsync("br-stranger");

        var adminClient = _factory.AuthedClient(admin.AccessToken);
        foreach (var owner in new[] { _ownerNear, _ownerMid, _ownerFar, _ownerLapsed })
        {
            var activate = await adminClient.PostAsJsonAsync(
                $"/api/admin/users/{owner.Id}/subscription/activate", new { tier = "basic", durationDays = 30 });
            Assert.Equal(HttpStatusCode.OK, activate.StatusCode);
        }

        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;

            var districts = await db.Districts.AsNoTracking().OrderBy(d => d.Id).ToListAsync();
            _govDamascus = districts[0].GovernorateId;
            _districtDamascus = districts[0].Id;
            var other = districts.First(d => d.GovernorateId != _govDamascus);
            _govOther = other.GovernorateId;
            _districtOther = other.Id;

            Agency Office(string name, SeededUser owner, int gov, DateTime createdAt)
            {
                var agency = Agency.Create($"{name} {_token}", $"{name}-{_token}", owner.Id, "SY", createdAt);
                agency.GovernorateId = gov;
                db.Agencies.Add(agency);
                return agency;
            }

            var near = Office("near", _ownerNear, _govDamascus, now.AddDays(-4));
            // "mid" is registered in another governorate; only its branch is in Damascus.
            var mid = Office("mid", _ownerMid, _govOther, now.AddDays(-3));
            var far = Office("far", _ownerFar, _govOther, now.AddDays(-2));
            var lapsed = Office("lapsed", _ownerLapsed, _govDamascus, now.AddDays(-1));
            await db.SaveChangesAsync();
            (_near, _mid, _far, _lapsed) = (near.Id, mid.Id, far.Id, lapsed.Id);

            db.AgencyBranches.Add(AgencyBranch.Create(mid.Id, "Mezzeh", _govDamascus, _districtDamascus, null, null, null,
                33.5000m, 36.2300m, true, now));
            var farBranch = AgencyBranch.Create(far.Id, "Aleppo HQ", _govOther, null, null, null, null, 36.2021m, 37.1343m, true, now);
            db.AgencyBranches.Add(farBranch);
            _farBranch = farBranch.Id;
            db.AgencyBranches.Add(AgencyBranch.Create(lapsed.Id, "Lapsed", _govDamascus, null, null, null, null,
                33.5140m, 36.2770m, true, now));
            await db.SaveChangesAsync();

            await db.UserAccounts.Where(u => u.Id == _ownerLapsed.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.PlanExpiresAt, now.AddDays(-40)));
        });
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return string.IsNullOrEmpty(text) ? default : JsonDocument.Parse(text).RootElement;
    }

    private object Branch(string name, decimal? lat = null, decimal? lng = null, bool isMain = false, int? district = null, int? gov = null)
        => new
        {
            name,
            governorateId = gov ?? _govDamascus,
            districtId = district,
            neighborhoodId = (int?)null,
            address = "Street 1",
            contactPhone = "+963 11 222 3333",
            latitude = lat,
            longitude = lng,
            isMain,
        };

    private static List<(string Name, bool IsMain)> Branches(JsonElement list)
        => list.EnumerateArray().Select(b => (b.GetProperty("name").GetString()!, b.GetProperty("isMain").GetBoolean())).ToList();

    [Fact]
    public async Task Owner_ManagesBranches_WithExactlyOneMainBranch()
    {
        var owner = _factory.AuthedClient(_ownerNear.AccessToken);

        // The first branch is main even if not asked.
        var list = await Json(await owner.PostAsJsonAsync($"/api/agencies/{_near}/branches", Branch("Main", HereLat + 0.009m, HereLng)));
        Assert.Equal([("Main", true)], Branches(list));

        list = await Json(await owner.PostAsJsonAsync($"/api/agencies/{_near}/branches", Branch("Second")));
        Assert.Equal([("Main", true), ("Second", false)], Branches(list));

        // Marking another branch main moves the mark.
        var second = list.EnumerateArray().Single(b => b.GetProperty("name").GetString() == "Second").GetProperty("id").GetGuid();
        list = await Json(await owner.PutAsJsonAsync($"/api/agencies/{_near}/branches/{second}",
            Branch("Second renamed", isMain: true, district: _districtDamascus)));
        Assert.Equal([("Second renamed", true), ("Main", false)], Branches(list));
        var renamed = list.EnumerateArray().First();
        Assert.Equal(_districtDamascus, renamed.GetProperty("districtId").GetInt32());
        Assert.Equal("+963 11 222 3333", renamed.GetProperty("contactPhone").GetString());

        // Removing the main branch makes the remaining (oldest) one main.
        list = await Json(await owner.DeleteAsync($"/api/agencies/{_near}/branches/{second}"));
        Assert.Equal([("Main", true)], Branches(list));

        // The public page shows the branches, with coordinates.
        var page = await Json(await Anonymous.GetAsync($"/api/agencies/near-{_token}"));
        var branch = Assert.Single(page.GetProperty("branches").EnumerateArray());
        Assert.Equal("Main", branch.GetProperty("name").GetString());
        Assert.Equal(HereLat + 0.009m, branch.GetProperty("latitude").GetDecimal());

        // The soft-deleted branch is kept in the table, not shown anywhere.
        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            Assert.True(await db.AgencyBranches.IgnoreQueryFilters().AnyAsync(b => b.Id == second && b.IsDeleted));
        });
    }

    [Fact]
    public async Task BranchManagement_IsOwnerOnly_AndCannotReachAnotherOfficesBranch()
    {
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await Anonymous.PostAsJsonAsync($"/api/agencies/{_far}/branches", Branch("x"))).StatusCode);

        var stranger = _factory.AuthedClient(_stranger.AccessToken);
        await Json(await stranger.PostAsJsonAsync($"/api/agencies/{_far}/branches", Branch("x")), HttpStatusCode.Forbidden);
        await Json(await stranger.DeleteAsync($"/api/agencies/{_far}/branches/{_farBranch}"), HttpStatusCode.Forbidden);

        // The owner of "mid" addressing "far"'s branch through their own office: not found, nothing changed.
        var midOwner = _factory.AuthedClient(_ownerMid.AccessToken);
        await Json(await midOwner.DeleteAsync($"/api/agencies/{_mid}/branches/{_farBranch}"), HttpStatusCode.NotFound);
        await Json(await midOwner.PostAsJsonAsync($"/api/agencies/{Guid.NewGuid()}/branches", Branch("x")), HttpStatusCode.NotFound);

        var page = await Json(await Anonymous.GetAsync($"/api/agencies/far-{_token}"));
        Assert.Single(page.GetProperty("branches").EnumerateArray());
    }

    [Fact]
    public async Task BranchInput_IsValidated_AndTheLimitIsEnforced()
    {
        var owner = _factory.AuthedClient(_ownerFar.AccessToken);

        await Json(await owner.PostAsJsonAsync($"/api/agencies/{_far}/branches", Branch("")), HttpStatusCode.UnprocessableEntity);
        await Json(await owner.PostAsJsonAsync($"/api/agencies/{_far}/branches", Branch("Half", lat: 33.5m)), HttpStatusCode.UnprocessableEntity);
        await Json(await owner.PostAsJsonAsync($"/api/agencies/{_far}/branches", Branch("Off", 95m, 36m)), HttpStatusCode.UnprocessableEntity);
        // A district of another governorate.
        await Json(await owner.PostAsJsonAsync($"/api/agencies/{_far}/branches",
            Branch("Wrong", district: _districtOther, gov: _govDamascus)), HttpStatusCode.UnprocessableEntity);
        await Json(await owner.PostAsJsonAsync($"/api/agencies/{_far}/branches", Branch("Unknown gov", gov: 999_999)),
            HttpStatusCode.UnprocessableEntity);

        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            for (var i = 1; i < AgencyBranch.MaxPerAgency; i++)
                db.AgencyBranches.Add(AgencyBranch.Create(_far, $"Extra {i}", _govOther, null, null, null, null, null, null, false, DateTime.UtcNow));
            await db.SaveChangesAsync();
        });

        var full = await Json(await owner.PostAsJsonAsync($"/api/agencies/{_far}/branches", Branch("One too many")), HttpStatusCode.Conflict);
        Assert.Equal("AGENCY_BRANCH_LIMIT", full.GetProperty("code").GetString());
    }

    [Fact]
    public async Task NearMe_ListsOfficesWithABranchInTheRadius_NearestFirst_WithDistance()
    {
        await Json(await _factory.AuthedClient(_ownerNear.AccessToken)
            .PostAsJsonAsync($"/api/agencies/{_near}/branches", Branch("Square", HereLat + 0.009m, HereLng)));

        var root = await Json(await Anonymous.GetAsync(
            $"/api/agencies?search={_token}&latitude={HereLat}&longitude={HereLng}&radiusKm=10&sort=Nearest"));
        var items = root.GetProperty("items").EnumerateArray().ToList();

        // "lapsed" has the closest branch of all but its owner's plan ended 40 days ago; "far" is in Aleppo.
        Assert.Equal(["near", "mid"], items.Select(i => i.GetProperty("name").GetString()!.Split(' ')[0]).ToList());
        Assert.Equal(2, root.GetProperty("totalCount").GetInt32());

        var nearDistance = items[0].GetProperty("distanceMeters").GetDouble();
        var midDistance = items[1].GetProperty("distanceMeters").GetDouble();
        Assert.InRange(nearDistance, 900, 1100);   // 0.009 degrees of latitude is about 1 km
        Assert.InRange(midDistance, 4000, 6000);
        Assert.Equal("Square", items[0].GetProperty("nearestBranchName").GetString());
        Assert.Equal("Mezzeh", items[1].GetProperty("nearestBranchName").GetString());

        // A smaller radius keeps only the nearest office; other sorts still restrict to the radius.
        var small = await Json(await Anonymous.GetAsync(
            $"/api/agencies?search={_token}&latitude={HereLat}&longitude={HereLng}&radiusKm=2&sort=Nearest"));
        Assert.Equal(1, small.GetProperty("totalCount").GetInt32());
        var newest = await Json(await Anonymous.GetAsync(
            $"/api/agencies?search={_token}&latitude={HereLat}&longitude={HereLng}&radiusKm=10&sort=Newest"));
        Assert.Equal(["mid", "near"], newest.GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("name").GetString()!.Split(' ')[0]).ToList());
        Assert.All(newest.GetProperty("items").EnumerateArray(), i => Assert.True(i.GetProperty("distanceMeters").GetDouble() > 0));

        // Bad requests are refused, not guessed.
        await Json(await Anonymous.GetAsync($"/api/agencies?latitude={HereLat}&longitude={HereLng}&radiusKm=60"), HttpStatusCode.UnprocessableEntity);
        await Json(await Anonymous.GetAsync($"/api/agencies?latitude={HereLat}"), HttpStatusCode.UnprocessableEntity);
        await Json(await Anonymous.GetAsync("/api/agencies?sort=Nearest"), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task PlaceFilterAndCounts_SeeTheBranches()
    {
        // "mid" is registered in another governorate but has a branch in Damascus: it is found there and counted once.
        var root = await Json(await Anonymous.GetAsync($"/api/agencies?search={_token}&governorateId={_govDamascus}&sort=Newest"));
        Assert.Equal(["mid", "near"], root.GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("name").GetString()!.Split(' ')[0]).ToList());

        var byDistrict = await Json(await Anonymous.GetAsync($"/api/agencies?search={_token}&districtId={_districtDamascus}"));
        Assert.Equal("mid", Assert.Single(byDistrict.GetProperty("items").EnumerateArray()).GetProperty("name").GetString()!.Split(' ')[0]);

        var facets = await Json(await Anonymous.GetAsync($"/api/agencies/directory/facets?governorateId={_govDamascus}"));
        int Count(string level, int id) => facets.GetProperty(level).EnumerateArray()
            .Where(f => f.GetProperty("id").GetInt32() == id).Select(f => f.GetProperty("count").GetInt32()).SingleOrDefault();
        // At least these offices (other test classes may share the database); "mid" is counted in both governorates.
        Assert.True(Count("governorates", _govDamascus) >= 2);
        Assert.True(Count("governorates", _govOther) >= 2);
        Assert.True(Count("districts", _districtDamascus) >= 1);
    }

    [Fact]
    public async Task Map_ShowsPlacedBranchesOfListedOfficesInsideTheBox()
    {
        var root = await Json(await Anonymous.GetAsync("/api/agencies/directory/map?minLat=33.4&minLng=36.1&maxLat=33.6&maxLng=36.4"));
        var markers = root.GetProperty("markers").EnumerateArray()
            .Where(m => m.GetProperty("name").GetString()!.EndsWith(_token)).ToList();

        var marker = Assert.Single(markers); // "mid"'s Mezzeh branch; "lapsed" is not listed, "far" is outside the box
        Assert.Equal(_mid, marker.GetProperty("agencyId").GetGuid());
        Assert.Equal("Mezzeh", marker.GetProperty("branchName").GetString());
        Assert.Equal($"mid-{_token}", marker.GetProperty("slug").GetString());
        Assert.False(root.GetProperty("isTruncated").GetBoolean());

        await Json(await Anonymous.GetAsync("/api/agencies/directory/map?minLat=33.6&minLng=36.1&maxLat=33.4&maxLng=36.4"),
            HttpStatusCode.UnprocessableEntity);
        await Json(await Anonymous.GetAsync("/api/agencies/directory/map?minLat=10&minLng=10&maxLat=40&maxLng=40"),
            HttpStatusCode.UnprocessableEntity);
    }
}
