using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using HudhudNestApi.Application.Locations;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.Locations;

/// <summary>The public read side of the catalog and the database rules under it, on a real PostgreSQL.</summary>
public sealed class LocationCatalogTests : LocationTestBase
{
    [Fact(DisplayName = "Public catalog reads need no login and return the hierarchy root first")]
    public async Task HierarchyAndCountriesArePublic()
    {
        var countries = await Get(Anonymous, "/api/locations/countries");
        Assert.Contains(W.Syria, Ids(countries));

        var path = await Get(Anonymous, $"/api/locations/{W.VillatNeighborhood}/hierarchy");
        var types = path.EnumerateArray().Select(n => n.GetProperty("type").GetString()).ToArray();
        Assert.Equal(new[] { "Country", "Governorate", "City", "District", "Neighborhood" }, types);

        var one = await Get(Anonymous, $"/api/locations/{W.VillatNeighborhood}");
        Assert.Equal(W.MazzehDistrict, one.GetProperty("parentId").GetInt32());
        Assert.Equal(W.Syria, one.GetProperty("path")[0].GetProperty("id").GetInt32());

        await Get(Anonymous, "/api/locations/99999999", HttpStatusCode.NotFound);
    }

    [Fact(DisplayName = "Children are direct children only; descendants skip levels")]
    public async Task ChildrenAndDescendants()
    {
        var govs = await Get(Anonymous, $"/api/locations/children?parentId={W.Syria}");
        Assert.Equal(new[] { W.DamascusGov, W.RifGov, W.AleppoGov }.OrderBy(i => i), Ids(govs).OrderBy(i => i));

        var districtsOfDamascusGov = await Get(Anonymous, $"/api/locations/children?parentId={W.DamascusGov}&type=District");
        Assert.Empty(districtsOfDamascusGov.EnumerateArray()); // districts hang under the city, not directly

        // A user who picked only the governorate still reaches the districts below the city level.
        var skipped = await Get(Anonymous, $"/api/locations/descendants?ancestorId={W.DamascusGov}&type=District");
        Assert.Equal(new[] { W.MazzehDistrict, W.JamiliyahDamascus }.OrderBy(i => i), Ids(skipped).OrderBy(i => i));
        Assert.DoesNotContain(W.JamiliyahAleppo, Ids(skipped));
    }

    [Fact(DisplayName = "Autocomplete is parent-scoped: the same district name in another city is not offered")]
    public async Task SearchIsParentScoped()
    {
        var all = await Get(Anonymous, "/api/locations/search?q=الجميلية");
        Assert.Contains(W.JamiliyahDamascus, Ids(all.GetProperty("items")));
        Assert.Contains(W.JamiliyahAleppo, Ids(all.GetProperty("items")));

        var scoped = await Get(Anonymous, $"/api/locations/search?q=الجميلية&parentId={W.DamascusCity}");
        var ids = Ids(scoped.GetProperty("items")).ToArray();
        Assert.Contains(W.JamiliyahDamascus, ids);
        Assert.DoesNotContain(W.JamiliyahAleppo, ids);
    }

    [Fact(DisplayName = "Autocomplete works in Arabic, English, without the definite article and with an alias")]
    public async Task SearchFindsEveryNameForm()
    {
        foreach (var q in new[] { "المزة", "مزة", "Mazzeh", "mazze" })
        {
            var r = await Get(Anonymous, $"/api/locations/search?q={Uri.EscapeDataString(q)}");
            Assert.True(Ids(r.GetProperty("items")).Contains(W.MazzehDistrict), $"'{q}' did not find Mazzeh");
        }

        await Post(AdminClient, $"/api/admin/locations/{W.MazzehDistrict}/aliases", new { name = "Mezzeh", language = "en", kind = "Alternative" });
        var viaAlias = await Get(Anonymous, "/api/locations/search?q=Mezzeh");
        var hit = viaAlias.GetProperty("items").EnumerateArray().First(i => i.GetProperty("id").GetInt32() == W.MazzehDistrict);
        Assert.Equal("Mezzeh", hit.GetProperty("matchedAlias").GetString());
    }

    [Fact(DisplayName = "Archived, inactive and pending places never reach the public catalog")]
    public async Task HiddenPlacesStayHidden()
    {
        await Post(AdminClient, $"/api/admin/locations/{W.JamiliyahAleppo}/deactivate", new { reason = "test" });
        var r = await Get(Anonymous, "/api/locations/search?q=الجميلية");
        Assert.DoesNotContain(W.JamiliyahAleppo, Ids(r.GetProperty("items")));
        Assert.Contains(W.JamiliyahDamascus, Ids(r.GetProperty("items")));

        // A pending proposal is not selectable either.
        var pending = await SubmitAsync(MemberClient, "District", W.DamascusCity, "حي اختبار جديد");
        Assert.Equal("Pending", pending.GetProperty("status").GetString());
        var search = await Get(Anonymous, "/api/locations/search?q=اختبار جديد");
        Assert.Empty(search.GetProperty("items").EnumerateArray());
    }

    [Fact(DisplayName = "The map endpoints require a login, and a too-short query is refused")]
    public async Task MapEndpointsRequireLogin()
    {
        var unauth = await Anonymous.PostAsync("/api/locations/map/search",
            JsonContent.Create(new { query = "شارع" }));
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        await Post(MemberClient, "/api/locations/map/search", new { query = "ab" }, HttpStatusCode.BadRequest);
        await Post(MemberClient, "/api/locations/map/reverse", new { latitude = 123m, longitude = 10m }, HttpStatusCode.BadRequest);
    }

    [Fact(DisplayName = "DB trigger: a child can never be ranked at or above its parent, even through raw SQL")]
    public async Task ParentRankTriggerBlocksBadHierarchy()
    {
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            // A City (rank 30) placed under a District (rank 40) would be a cycle-prone hierarchy.
            await db.Database.ExecuteSqlAsync($@"
                INSERT INTO ""Locations"" (""CountryCode"",""Type"",""ParentLocationId"",""Path"",""Depth"",""OfficialName"",""NameAr"",""NameEn"",""NormalizedKey"",""SearchText"",
                    ""Source"",""VerificationStatus"",""ApprovalStatus"",""AutoApproved"",""IsActive"",""IsArchived"",""SortOrder"",""CreatedAt"",""UpdatedAt"")
                SELECT 'SY', ""Type""-""Type""+30, {W.MazzehDistrict}, '/x/', 5, 'bad','bad','bad','bad','bad', 0,0,1,false,true,false,0,now(),now()
                FROM ""Locations"" WHERE ""Id"" = {W.MazzehDistrict}");
        }));
        Assert.Contains("rank", ex.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact(DisplayName = "Legacy sync is idempotent and maps every old governorate, district and neighborhood")]
    public async Task LegacySyncIsIdempotent()
    {
        var (g, d, n) = await InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var gov = Governorate.Create("محافظة قديمة", "Legacy Governorate");
            db.Governorates.Add(gov);
            await db.SaveChangesAsync();
            var dis = District.Create(gov.Id, "منطقة قديمة", "Legacy District");
            db.Districts.Add(dis);
            await db.SaveChangesAsync();
            var nei = Neighborhood.Create(dis.Id, "حي قديم", "Legacy Neighborhood");
            db.Neighborhoods.Add(nei);
            await db.SaveChangesAsync();
            return (gov.Id, dis.Id, nei.Id);
        });

        var sync = await InScope(sp => sp.GetRequiredService<ILocationLegacySync>().SyncAllAsync());
        Assert.True(sync.GovernoratesLinked >= 1 && sync.DistrictsLinked >= 1 && sync.NeighborhoodsLinked >= 1);
        Assert.Equal(0, sync.Unmappable);

        var second = await InScope(sp => sp.GetRequiredService<ILocationLegacySync>().SyncAllAsync());
        Assert.Equal(0, second.GovernoratesLinked + second.DistrictsLinked + second.NeighborhoodsLinked + second.CountriesCreated);

        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var nei = await db.Locations.AsNoTracking().SingleAsync(l => l.LegacyNeighborhoodId == n);
            var dis = await db.Locations.AsNoTracking().SingleAsync(l => l.LegacyDistrictId == d);
            var gov = await db.Locations.AsNoTracking().SingleAsync(l => l.LegacyGovernorateId == g);
            Assert.Equal(dis.Id, nei.ParentLocationId);
            Assert.Equal(gov.Id, dis.ParentLocationId);
            Assert.StartsWith(gov.Path, nei.Path);
            Assert.Equal(nei.Depth, dis.Depth + 1);
            Assert.DoesNotContain(await db.Locations.AsNoTracking().ToListAsync(), l => l.Path == "/");
        });
    }
}
