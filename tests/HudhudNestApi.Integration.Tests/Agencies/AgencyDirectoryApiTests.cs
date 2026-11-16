using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Persistence.Seeds;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Agencies;

/// <summary>
/// Offices directory and administrative verification over real HTTP and real PostgreSQL: who is listed
/// (active office, owner plan current or inside the grace period), the filters (name, place, deal, property
/// type, verified, rating), the orderings, the place counts, the extended public office page, and the
/// admin verification flow with its history and authorization.
/// </summary>
public sealed class AgencyDirectoryApiTests : IAsyncLifetime
{
    private readonly InvestmentApiTestFactory _factory = new();
    private readonly string _token = Guid.NewGuid().ToString("N")[..8];

    private SeededUser _admin = null!;
    private SeededUser _ownerA = null!;
    private SeededUser _ownerB = null!;
    private SeededUser _ownerGrace = null!;
    private SeededUser _ownerLapsed = null!;
    private SeededUser _ownerNoPlan = null!;
    private SeededUser _ownerInactive = null!;
    private SeededUser _rater = null!;

    private Guid _agencyA;
    private Guid _agencyB;
    private Guid _agencyGrace;
    private int _govA;
    private int _govB;
    private int _districtA;
    private int _propertyTypeA;
    private Guid _listingA;
    private Guid _independentListing;

    private HttpClient Anonymous => _factory.CreateClient();

    public async Task InitializeAsync()
    {
        await _factory.PrepareDatabaseAsync();
        await _factory.InScopeAsync(services => DatabaseSeeder.SeedAsync(services));
        await _factory.InScopeAsync(services => services.GetRequiredService<ICommonLookupService>().RefreshAllAsync());

        _admin = await _factory.SeedUserAsync("dir-admin", RoleNames.Admin);
        _ownerA = await _factory.SeedUserAsync("dir-a");
        _ownerB = await _factory.SeedUserAsync("dir-b");
        _ownerGrace = await _factory.SeedUserAsync("dir-grace");
        _ownerLapsed = await _factory.SeedUserAsync("dir-lapsed");
        _ownerNoPlan = await _factory.SeedUserAsync("dir-noplan");
        _ownerInactive = await _factory.SeedUserAsync("dir-inactive");
        _rater = await _factory.SeedUserAsync("dir-rater");

        var adminClient = _factory.AuthedClient(_admin.AccessToken);
        foreach (var owner in new[] { _ownerA, _ownerB, _ownerGrace, _ownerLapsed, _ownerInactive })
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
            var firstDistrict = districts.First();
            _govA = firstDistrict.GovernorateId;
            _districtA = firstDistrict.Id;
            _govB = districts.First(d => d.GovernorateId != _govA).GovernorateId;
            var propertyTypes = await db.PropertyTypes.AsNoTracking().OrderBy(t => t.Id).Select(t => t.Id).Take(2).ToListAsync();
            _propertyTypeA = propertyTypes[0];

            Agency Office(string name, SeededUser owner, int? gov, int? district, DateTime createdAt)
            {
                var agency = Agency.Create($"{name} {_token}", $"{name}-{_token}", owner.Id, "SY", createdAt);
                agency.GovernorateId = gov;
                agency.DistrictId = district;
                db.Agencies.Add(agency);
                return agency;
            }

            var a = Office("alpha", _ownerA, _govA, _districtA, now.AddDays(-20));
            var b = Office("beta", _ownerB, _govB, null, now.AddDays(-10));
            var grace = Office("grace", _ownerGrace, _govA, null, now.AddDays(-5));
            Office("lapsed", _ownerLapsed, _govA, null, now.AddDays(-4));
            Office("noplan", _ownerNoPlan, _govA, null, now.AddDays(-3));
            var inactive = Office("inactive", _ownerInactive, _govA, null, now.AddDays(-2));
            inactive.Deactivate(now);
            await db.SaveChangesAsync();
            (_agencyA, _agencyB, _agencyGrace) = (a.Id, b.Id, grace.Id);

            // Office A: two live sale listings of type A, one expired (not counted), one live short stay.
            for (var i = 0; i < 2; i++)
            {
                var p = Property.Create($"A sale {i}", "d", _ownerA.Id, ListingType.ForSale);
                p.PropertyTypeId = _propertyTypeA;
                p.Latitude = 33.5138m + i * 0.001m;
                p.Longitude = 36.2765m;
                if (i == 0) _listingA = p.Id;
                p.SetAgency(a.Id);
                db.Properties.Add(p);
            }
            var expired = Property.Create("A expired", "d", _ownerA.Id, ListingType.ForRent);
            expired.SetAgency(a.Id);
            expired.ExpiresAt = now.AddDays(-1);
            db.Properties.Add(expired);

            var accommodationTypeId = await db.AccommodationTypes.Select(t => t.Id).FirstAsync();
            var stay = ShortStayListing.Create(_ownerA.Id, accommodationTypeId, "A chalet", "desc", 4, 2, 1,
                new TimeOnly(14, 0), new TimeOnly(11, 0), null, null);
            stay.SetAgency(a.Id);
            db.ShortStayListings.Add(stay);

            // Office B: one live rent listing; rated 5 by one customer.
            var rent = Property.Create("B rent", "d", _ownerB.Id, ListingType.ForRent);
            rent.SetAgency(b.Id);
            rent.Latitude = 33.5140m;
            rent.Longitude = 36.2770m;
            var independent = Property.Create("Independent", "d", _rater.Id, ListingType.ForRent);
            independent.Latitude = 33.5141m;
            independent.Longitude = 36.2771m;
            db.Properties.Add(independent);
            _independentListing = independent.Id;
            db.Properties.Add(rent);
            db.AgencyRatings.Add(AgencyRating.Create(b.Id, _rater.Id, 5, 5, 5, 5));
            // Office A rated 3.
            db.AgencyRatings.Add(AgencyRating.Create(a.Id, _rater.Id, 3, 3, 3, 3));
            await db.SaveChangesAsync();

            // A short stay is only live once published; the domain rules for publishing need photos and
            // prices, so the flag is set directly for this read-side test.
            await db.ShortStayListings.Where(l => l.Id == stay.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.IsPublished, true));

            // Plans: grace = ended 10 days ago (still listed), lapsed = ended 40 days ago (not listed).
            await db.UserAccounts.Where(u => u.Id == _ownerGrace.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.PlanExpiresAt, now.AddDays(-10)));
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

    private async Task<List<string>> NamesAsync(string query)
    {
        var root = await Json(await Anonymous.GetAsync($"/api/agencies?search={_token}&{query}"));
        return root.GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("name").GetString()!.Split(' ')[0])
            .ToList();
    }

    [Fact]
    public async Task Directory_IsPublic_AndListsOnlyActiveOfficesWithACurrentOrGracePlan()
    {
        var root = await Json(await Anonymous.GetAsync($"/api/agencies?search={_token}&sort=Newest"));

        var names = root.GetProperty("items").EnumerateArray()
            .Select(i => i.GetProperty("name").GetString()!.Split(' ')[0]).ToList();
        Assert.Equal(["grace", "beta", "alpha"], names);
        Assert.Equal(3, root.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task Card_CarriesCountsRatingAndVerification_AndCountsOnlyLiveListings()
    {
        var root = await Json(await Anonymous.GetAsync($"/api/agencies?search=alpha%20{_token}"));
        var card = Assert.Single(root.GetProperty("items").EnumerateArray());

        Assert.Equal(_agencyA, card.GetProperty("id").GetGuid());
        Assert.Equal($"alpha-{_token}", card.GetProperty("slug").GetString());
        Assert.Equal(3, card.GetProperty("activeListingCount").GetInt32()); // 2 sale + 1 short stay; expired excluded
        Assert.Equal(3.0, card.GetProperty("ratingAverage").GetDouble());
        Assert.Equal(1, card.GetProperty("ratingCount").GetInt32());
        Assert.Equal("Unverified", card.GetProperty("verificationStatus").GetString());
        Assert.Equal(_govA, card.GetProperty("governorateId").GetInt32());
    }

    [Fact]
    public async Task Filters_PlaceDealTypeAndRating_MatchOneLiveListing()
    {
        Assert.Equal(["alpha", "grace"], (await NamesAsync($"governorateId={_govA}")).Order().ToList());
        Assert.Equal(["alpha"], await NamesAsync($"districtId={_districtA}"));
        Assert.Equal(["alpha"], await NamesAsync("deal=Sale"));
        Assert.Equal(["beta"], await NamesAsync("deal=Rent")); // A's rent listing is expired
        Assert.Equal(["alpha"], await NamesAsync("deal=ShortStay"));
        Assert.Empty(await NamesAsync("deal=Investment"));
        Assert.Equal(["alpha"], await NamesAsync($"propertyTypeId={_propertyTypeA}"));
        Assert.Empty(await NamesAsync($"propertyTypeId={_propertyTypeA}&deal=Rent"));
        Assert.Equal(["beta"], await NamesAsync("minRating=4"));
    }

    [Fact]
    public async Task Sorts_ByListings_ByRating_AndNewest_WithoutUsingVerification()
    {
        Assert.Equal(["alpha", "beta", "grace"], await NamesAsync("sort=MostListings"));
        Assert.Equal(["beta", "alpha", "grace"], await NamesAsync("sort=TopRated"));

        // Verifying the office with the fewest listings must not move it up.
        await Json(await _factory.AuthedClient(_admin.AccessToken).PutAsJsonAsync(
            $"/api/admin/agencies/{_agencyGrace}/verification", new { status = "Verified", reason = "سجل تجاري" }));
        Assert.Equal(["alpha", "beta", "grace"], await NamesAsync("sort=MostListings"));
        Assert.Equal(["grace"], await NamesAsync("verifiedOnly=true"));
    }

    [Fact]
    public async Task Search_TreatsLikeWildcardsAsText_AndBadInputIs422()
    {
        var wildcard = await Json(await Anonymous.GetAsync("/api/agencies?search=%25"));
        Assert.DoesNotContain(wildcard.GetProperty("items").EnumerateArray(),
            i => i.GetProperty("name").GetString()!.Contains(_token));
        await Json(await Anonymous.GetAsync("/api/agencies?pageSize=500"), HttpStatusCode.UnprocessableEntity);
        await Json(await Anonymous.GetAsync("/api/agencies?minRating=9"), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Facets_CountListedOfficesPerPlace()
    {
        var root = await Json(await Anonymous.GetAsync($"/api/agencies/directory/facets?governorateId={_govA}"));

        var govA = root.GetProperty("governorates").EnumerateArray().Single(f => f.GetProperty("id").GetInt32() == _govA);
        Assert.Equal(2, govA.GetProperty("count").GetInt32()); // alpha + grace; lapsed, noplan and inactive excluded
        var district = root.GetProperty("districts").EnumerateArray().Single(f => f.GetProperty("id").GetInt32() == _districtA);
        Assert.Equal(1, district.GetProperty("count").GetInt32());
        Assert.Empty(root.GetProperty("neighborhoods").EnumerateArray());
    }

    [Fact]
    public async Task PublicOfficePage_ShowsVerificationAndLiveListingCount()
    {
        var page = await Json(await Anonymous.GetAsync($"/api/agencies/alpha-{_token}"));

        Assert.Equal(3, page.GetProperty("activeListingCount").GetInt32());
        Assert.Equal("Unverified", page.GetProperty("verificationStatus").GetString());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("verifiedAt").ValueKind);
    }

    [Fact]
    public async Task AdminVerification_RecordsHistoryAndAudit_AndIsAdminOnly()
    {
        var admin = _factory.AuthedClient(_admin.AccessToken);
        var owner = _factory.AuthedClient(_ownerA.AccessToken);

        await Json(await Anonymous.GetAsync("/api/admin/agencies"), HttpStatusCode.Unauthorized);
        await Json(await owner.GetAsync("/api/admin/agencies"), HttpStatusCode.Forbidden);
        await Json(await owner.PutAsJsonAsync($"/api/admin/agencies/{_agencyA}/verification",
            new { status = "Verified", reason = "self" }), HttpStatusCode.Forbidden);

        await Json(await admin.PutAsJsonAsync($"/api/admin/agencies/{_agencyA}/verification",
            new { status = "Verified", reason = " " }), HttpStatusCode.UnprocessableEntity);
        await Json(await admin.PutAsJsonAsync($"/api/admin/agencies/{Guid.NewGuid()}/verification",
            new { status = "Verified", reason = "x" }), HttpStatusCode.NotFound);

        var pending = await Json(await admin.PutAsJsonAsync($"/api/admin/agencies/{_agencyA}/verification",
            new { status = "Pending", reason = "طلب المستندات" }));
        Assert.Equal("Pending", pending.GetProperty("verificationStatus").GetString());
        await Json(await admin.PutAsJsonAsync($"/api/admin/agencies/{_agencyA}/verification",
            new { status = "Pending", reason = "again" }), HttpStatusCode.Conflict);

        var verified = await Json(await admin.PutAsJsonAsync($"/api/admin/agencies/{_agencyA}/verification",
            new { status = "Verified", reason = "سجل تجاري مطابق" }));
        Assert.Equal("Verified", verified.GetProperty("verificationStatus").GetString());
        Assert.NotEqual(JsonValueKind.Null, verified.GetProperty("verifiedAt").ValueKind);

        var history = (await Json(await admin.GetAsync($"/api/admin/agencies/{_agencyA}/verification-history")))
            .EnumerateArray().ToList();
        Assert.Equal(2, history.Count);
        Assert.Equal("Verified", history[0].GetProperty("toStatus").GetString());
        Assert.Equal("Pending", history[0].GetProperty("fromStatus").GetString());
        Assert.Equal("سجل تجاري مطابق", history[0].GetProperty("reason").GetString());
        Assert.Equal(_admin.Id, history[0].GetProperty("actorUserId").GetGuid());

        var (row, audits) = await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var agency = await db.Agencies.AsNoTracking().SingleAsync(x => x.Id == _agencyA);
            var count = await db.AuditLogs.CountAsync(l => l.Action == "AgencyVerificationChangedByAdmin");
            return (agency, count);
        });
        Assert.Equal(_admin.Id, row.VerifiedByUserId);
        Assert.Equal(2, audits);

        var page = await Json(await Anonymous.GetAsync($"/api/agencies/alpha-{_token}"));
        Assert.Equal("Verified", page.GetProperty("verificationStatus").GetString());

        // The admin list puts the pending queue first and finds offices by name.
        var list = await Json(await admin.GetAsync($"/api/admin/agencies?search={_token}&status=Verified"));
        Assert.Equal(_agencyA, Assert.Single(list.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task ListingPage_CarriesTheOfficeCard_OnlyForAnActiveOffice()
    {
        var page = await Json(await Anonymous.GetAsync($"/api/properties/{_listingA}"));
        Assert.Equal($"alpha {_token}", page.GetProperty("agencyName").GetString());
        Assert.Equal($"alpha-{_token}", page.GetProperty("agencySlug").GetString());
        Assert.False(page.GetProperty("agencyIsVerified").GetBoolean());
        Assert.Equal(3.0, page.GetProperty("agencyRatingAverage").GetDouble());
        Assert.Equal(1, page.GetProperty("agencyRatingCount").GetInt32());

        var independent = await Json(await Anonymous.GetAsync($"/api/properties/{_independentListing}"));
        Assert.Equal(JsonValueKind.Null, independent.GetProperty("agencyName").ValueKind);
    }

    [Fact]
    public async Task NearMe_CanBeLimitedToOneOffice()
    {
        var all = await Json(await Anonymous.GetAsync("/api/properties/geo-search?latitude=33.5138&longitude=36.2765&radiusKm=5&pageSize=50"));
        var allIds = all.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(_independentListing, allIds);

        var office = await Json(await Anonymous.GetAsync(
            $"/api/properties/geo-search?latitude=33.5138&longitude=36.2765&radiusKm=5&pageSize=50&agencyId={_agencyA}"));
        var ids = office.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        Assert.Equal(2, ids.Count);
        Assert.Contains(_listingA, ids);
        Assert.DoesNotContain(_independentListing, ids);
    }
}
