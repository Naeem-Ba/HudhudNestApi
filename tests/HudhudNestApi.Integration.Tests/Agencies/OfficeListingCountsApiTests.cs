using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Investments.Entities;
using HudhudNestApi.Domain.Investments.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Persistence.Seeds;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Agencies;

/// <summary>
/// One definition of "an active listing of an office" (OfficeListingRules), over real HTTP and PostgreSQL: the four
/// kinds (sale, rent, short stay, investment) are all counted, every inactive state is not, and the directory card,
/// the public office page, the admin list and the directory filters report the same numbers.
/// </summary>
public sealed class OfficeListingCountsApiTests : IAsyncLifetime
{
    private readonly InvestmentApiTestFactory _factory = new();
    private readonly string _token = Guid.NewGuid().ToString("N")[..8];

    private SeededUser _admin = null!;
    private SeededUser _ownerX = null!;
    private SeededUser _ownerY = null!;
    private Guid _agencyX;
    private Guid _agencyY;

    private HttpClient Anonymous => _factory.CreateClient();

    public async Task InitializeAsync()
    {
        await _factory.PrepareDatabaseAsync();
        await _factory.InScopeAsync(services => DatabaseSeeder.SeedAsync(services));
        await _factory.InScopeAsync(services => services.GetRequiredService<ICommonLookupService>().RefreshAllAsync());

        _admin = await _factory.SeedUserAsync("cnt-admin", RoleNames.Admin);
        _ownerX = await _factory.SeedUserAsync("cnt-x");
        _ownerY = await _factory.SeedUserAsync("cnt-y");

        var adminClient = _factory.AuthedClient(_admin.AccessToken);
        foreach (var owner in new[] { _ownerX, _ownerY })
        {
            var activate = await adminClient.PostAsJsonAsync(
                $"/api/admin/users/{owner.Id}/subscription/activate", new { tier = "basic", durationDays = 30 });
            Assert.Equal(HttpStatusCode.OK, activate.StatusCode);
        }

        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;

            var x = Agency.Create($"cx {_token}", $"cx-{_token}", _ownerX.Id, "SY", now.AddDays(-2));
            var y = Agency.Create($"cy {_token}", $"cy-{_token}", _ownerY.Id, "SY", now.AddDays(-1));
            db.Agencies.AddRange(x, y);
            await db.SaveChangesAsync();
            (_agencyX, _agencyY) = (x.Id, y.Id);

            Property Listing(string title, SeededUser owner, Agency? office, ListingType type)
            {
                var property = Property.Create(title, "d", owner.Id, type);
                if (office is not null) property.SetAgency(office.Id);
                db.Properties.Add(property);
                return property;
            }

            // ── Office X: live properties ─────────────────────────────
            Listing("X sale 1", _ownerX, x, ListingType.ForSale);
            Listing("X sale 2", _ownerX, x, ListingType.ForSale);
            Listing("X rent 1", _ownerX, x, ListingType.ForRent);
            Listing("X both", _ownerX, x, ListingType.ForRentAndSale);           // one listing, counted once
            Listing("X reserved", _ownerX, x, ListingType.ForSale).ChangeStatus(PropertyStatus.Reserved); // still on the market

            // ── Office X: properties that are NOT live ────────────────
            Listing("X draft", _ownerX, x, ListingType.ForSale).Unpublish();
            Listing("X sold", _ownerX, x, ListingType.ForSale).ChangeStatus(PropertyStatus.Sold);
            Listing("X rented", _ownerX, x, ListingType.ForRent).ChangeStatus(PropertyStatus.Rented);
            Listing("X archived", _ownerX, x, ListingType.ForSale).ChangeStatus(PropertyStatus.Archived);
            Listing("X expired", _ownerX, x, ListingType.ForRent).ExpiresAt = now.AddDays(-1);
            Listing("X taken down", _ownerX, x, ListingType.ForSale).TakeDown(_admin.Id, "test");
            var deleted = Listing("X deleted", _ownerX, x, ListingType.ForSale);
            Listing("Independent sale", _ownerX, null, ListingType.ForSale);       // no office: nobody's count

            // ── Investments: the properties they are built on ─────────
            var ownProperty = Listing("X own investment asset", _ownerX, null, ListingType.ForSale);
            var foreignProperty = Listing("Foreign investment asset", _ownerY, null, ListingType.ForSale);
            var takenDownAsset = Listing("Taken down asset", _ownerX, null, ListingType.ForSale);
            takenDownAsset.TakeDown(_admin.Id, "test");
            var deletedAsset = Listing("Deleted asset", _ownerX, null, ListingType.ForSale);
            var yAsset = Listing("Y asset", _ownerY, null, ListingType.ForSale);
            await db.SaveChangesAsync();

            InvestmentProject Project(string title, Property asset, Agency? offering, SeededUser owner)
            {
                var project = InvestmentProject.Create(asset.Id, owner.Id, title, "desc", InvestmentProjectType.Residential,
                    "USD", offering?.Id);
                db.InvestmentProjects.Add(project);
                return project;
            }

            var published = new List<InvestmentProject>
            {
                Project("X live 1", ownProperty, x, _ownerX),             // counted for X
                Project("X live 2 (foreign asset)", foreignProperty, x, _ownerX), // counted for X: the OFFERING office decides
                Project("X taken down asset", takenDownAsset, x, _ownerX),       // not live: property taken down
                Project("X deleted asset", deletedAsset, x, _ownerX),            // not live: property deleted
                Project("Y live", yAsset, y, _ownerY),                           // counted for Y only
            };
            Project("X draft project", ownProperty, x, _ownerX);                 // Draft: not live
            await db.SaveChangesAsync();

            // ── Short stays: one live, one never published, one published then deleted ──
            var accommodationTypeId = await db.AccommodationTypes.Select(t => t.Id).FirstAsync();
            ShortStayListing Stay(string title)
            {
                var stay = ShortStayListing.Create(_ownerX.Id, accommodationTypeId, title, "desc", 4, 2, 1,
                    new TimeOnly(14, 0), new TimeOnly(11, 0), null, null);
                stay.SetAgency(x.Id);
                db.ShortStayListings.Add(stay);
                return stay;
            }
            var liveStay = Stay("X stay live");
            var unpublishedStay = Stay("X stay draft");
            var deletedStay = Stay("X stay deleted");
            await db.SaveChangesAsync();

            // The domain rules for publishing need photos and prices, so the read-side flags are set directly.
            await db.ShortStayListings.Where(l => l.Id == liveStay.Id || l.Id == deletedStay.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.IsPublished, true));
            await db.ShortStayListings.Where(l => l.Id == deletedStay.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(l => l.IsDeleted, true));
            await db.Properties.Where(p => p.Id == deleted.Id || p.Id == deletedAsset.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.IsDeleted, true));

            var publishedIds = published.Select(p => p.Id).ToList();
            await db.InvestmentProjects.Where(p => publishedIds.Contains(p.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, InvestmentProjectStatus.Published));
            _ = unpublishedStay;
        });
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement;
    }

    private async Task<JsonElement> CardAsync(string office)
    {
        var root = await Json(await Anonymous.GetAsync($"/api/agencies?search={office}%20{_token}"));
        return Assert.Single(root.GetProperty("items").EnumerateArray()).Clone();
    }

    private static void AssertBreakdown(JsonElement counts, int sale, int rent, int saleAndRent, int shortStay, int investment)
    {
        Assert.Equal(sale, counts.GetProperty("sale").GetInt32());
        Assert.Equal(rent, counts.GetProperty("rent").GetInt32());
        Assert.Equal(saleAndRent, counts.GetProperty("saleAndRent").GetInt32());
        Assert.Equal(shortStay, counts.GetProperty("shortStay").GetInt32());
        Assert.Equal(investment, counts.GetProperty("investment").GetInt32());
        Assert.Equal(sale + rent + saleAndRent + shortStay + investment, counts.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task DirectoryCard_CountsAllFourKinds_AndNothingThatIsNotLive()
    {
        var card = await CardAsync("cx");

        // sale: 2 + reserved 1; rent: 1; both: 1; short stay: 1; investment: 2. Draft, sold, rented, archived, expired,
        // taken down, deleted, independent and every non-live project or short stay are out.
        Assert.Equal(8, card.GetProperty("activeListingCount").GetInt32());
        AssertBreakdown(card.GetProperty("listingCounts"), sale: 3, rent: 1, saleAndRent: 1, shortStay: 1, investment: 2);
    }

    [Fact]
    public async Task InvestmentIsCountedForTheOfferingOffice_NotTheOwnerOfTheProperty()
    {
        var card = await CardAsync("cy");

        // Y owns the foreign asset X offers, but X is the offering office; Y offers one project of its own.
        Assert.Equal(1, card.GetProperty("activeListingCount").GetInt32());
        AssertBreakdown(card.GetProperty("listingCounts"), sale: 0, rent: 0, saleAndRent: 0, shortStay: 0, investment: 1);
    }

    [Fact]
    public async Task PublicOfficePage_AndAdminList_ReportTheSameNumberAsTheCard()
    {
        var page = await Json(await Anonymous.GetAsync($"/api/agencies/cx-{_token}"));
        Assert.Equal(8, page.GetProperty("activeListingCount").GetInt32());
        AssertBreakdown(page.GetProperty("listingCounts"), sale: 3, rent: 1, saleAndRent: 1, shortStay: 1, investment: 2);

        var admin = _factory.AuthedClient(_admin.AccessToken);
        var list = await Json(await admin.GetAsync($"/api/admin/agencies?search={_token}"));
        var byName = list.GetProperty("items").EnumerateArray()
            .ToDictionary(i => i.GetProperty("name").GetString()!.Split(' ')[0], i => i.GetProperty("activeListingCount").GetInt32());
        Assert.Equal(8, byName["cx"]);
        Assert.Equal(1, byName["cy"]);
    }

    [Fact]
    public async Task DealFilters_UseTheSameRule_AsTheCount()
    {
        async Task<List<string>> Names(string query)
        {
            var root = await Json(await Anonymous.GetAsync($"/api/agencies?search={_token}&{query}"));
            return root.GetProperty("items").EnumerateArray()
                .Select(i => i.GetProperty("name").GetString()!.Split(' ')[0]).Order().ToList();
        }

        Assert.Equal(["cx", "cy"], await Names("deal=Investment"));   // both offer a live project
        Assert.Equal(["cx"], await Names("deal=Sale"));
        Assert.Equal(["cx"], await Names("deal=Rent"));
        Assert.Equal(["cx"], await Names("deal=ShortStay"));
        // Most listings first: X (8) before Y (1).
        var ordered = await Json(await Anonymous.GetAsync($"/api/agencies?search={_token}&sort=MostListings"));
        Assert.Equal("cx", ordered.GetProperty("items")[0].GetProperty("name").GetString()!.Split(' ')[0]);
    }

    [Fact]
    public async Task OfficeInvestmentCount_EqualsThePublicProjectListForThatOffice()
    {
        foreach (var (agencyId, expected) in new[] { (_agencyX, 2), (_agencyY, 1) })
        {
            var list = await Json(await Anonymous.GetAsync($"/api/investments/projects?agencyId={agencyId}&pageSize=50"));
            Assert.Equal(expected, list.GetProperty("totalCount").GetInt32());
        }
    }
}
