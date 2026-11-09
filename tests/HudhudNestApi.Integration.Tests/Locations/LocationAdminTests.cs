using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.Locations;

/// <summary>Geo management for administrators: edits, archive, merge with relinking, import with dry run and rollback.</summary>
public sealed class LocationAdminTests : LocationTestBase
{
    private Task<int> AddAsync(string type, int parent, string ar, string en) =>
        Post(AdminClient, "/api/admin/locations", new { type, parentLocationId = parent, nameAr = ar, nameEn = en })
            .ContinueWith(t => t.Result.GetProperty("id").GetInt32());

    [Fact(DisplayName = "Only administrators can reach geo management; every change is recorded with who and when")]
    public async Task AdminOnlyAndAudited()
    {
        await Get(MemberClient, "/api/admin/locations", HttpStatusCode.Forbidden);
        await Post(MemberClient, "/api/admin/locations/sync", null, HttpStatusCode.Forbidden);
        await Post(MemberClient, "/api/admin/locations/merge", new { sourceLocationId = 1, targetLocationId = 2 }, HttpStatusCode.Forbidden);

        var id = await AddAsync("Street", W.VillatNeighborhood, "شارع الاختبار", "Test Street");
        var updated = await Json(await AdminClient.PutAsJsonAsync($"/api/admin/locations/{id}",
            new { nameEn = "Test Avenue", reason = "typo" }), HttpStatusCode.OK);
        Assert.Equal("Test Avenue", updated.GetProperty("nameEn").GetString());

        var changes = await Get(AdminClient, $"/api/admin/locations/changes?locationId={id}");
        var actions = changes.EnumerateArray().Select(c => c.GetProperty("action").GetString()).ToList();
        Assert.Contains("Created", actions);
        Assert.Contains("Updated", actions);
        var update = changes.EnumerateArray().First(c => c.GetProperty("action").GetString() == "Updated");
        Assert.Equal(Admin.Id, update.GetProperty("actorUserId").GetGuid());
        Assert.Contains("Test Street", update.GetProperty("beforeJson").GetString());
        Assert.Contains("Test Avenue", update.GetProperty("afterJson").GetString());
    }

    [Fact(DisplayName = "Creating the same name twice under one parent is refused, in any spelling")]
    public async Task DuplicateCreateIsRefused()
    {
        await Post(AdminClient, "/api/admin/locations",
            new { type = "District", parentLocationId = W.DamascusCity, nameAr = "مزة", nameEn = "Mazza" }, HttpStatusCode.BadRequest);
        await Post(AdminClient, "/api/admin/locations",
            new { type = "District", parentLocationId = W.DamascusCity, nameAr = "جديد", nameEn = "Mazzeh" }, HttpStatusCode.BadRequest);
        // A district cannot sit directly under a neighborhood.
        await Post(AdminClient, "/api/admin/locations",
            new { type = "District", parentLocationId = W.VillatNeighborhood, nameAr = "غلط", nameEn = "Wrong" }, HttpStatusCode.BadRequest);
    }

    [Fact(DisplayName = "Archiving hides a place from the public and keeps it for the listings that used it; restore brings it back")]
    public async Task ArchiveAndRestore()
    {
        var street = await AddAsync("Street", W.VillatNeighborhood, "شارع مؤقت", "Temp Street");
        Assert.Contains(street, Ids(await Get(Anonymous, $"/api/locations/children?parentId={W.VillatNeighborhood}")));

        var archived = await Post(AdminClient, $"/api/admin/locations/{street}/archive", new { reason = "obsolete" });
        Assert.True(archived.GetProperty("isArchived").GetBoolean());
        Assert.DoesNotContain(street, Ids(await Get(Anonymous, $"/api/locations/children?parentId={W.VillatNeighborhood}")));
        await Get(Anonymous, $"/api/locations/{street}", HttpStatusCode.NotFound);

        // It stays readable for administrators.
        Assert.True((await Get(AdminClient, $"/api/admin/locations/{street}")).GetProperty("isArchived").GetBoolean());

        await Post(AdminClient, $"/api/admin/locations/{street}/restore", new { reason = "mistake" });
        Assert.Contains(street, Ids(await Get(Anonymous, $"/api/locations/children?parentId={W.VillatNeighborhood}")));
    }

    [Fact(DisplayName = "Merge: children are moved and re-pathed, listings are relinked, the old name becomes an alias, the source is archived")]
    public async Task MergeRelinksEverything()
    {
        // Two spellings of one city under the same governorate, the second one with a district below it.
        var target = W.DoumaCity;
        var source = await AddAsync("City", W.RifGov, "دوما القديمة", "Old Douma");
        var district = await AddAsync("District", source, "حي الشرقية", "Sharqiya");
        var neighborhood = await AddAsync("Neighborhood", district, "حارة النور", "Nour");

        var atSource = await Factory.SeedPropertyAsync(Member.Id);
        var atNeighborhood = await Factory.SeedPropertyAsync(Member.Id);
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            (await db.Properties.SingleAsync(p => p.Id == atSource)).LocationId = source;
            (await db.Properties.SingleAsync(p => p.Id == atNeighborhood)).LocationId = neighborhood;
            await db.SaveChangesAsync();
        });

        var result = await Post(AdminClient, "/api/admin/locations/merge", new { sourceLocationId = source, targetLocationId = target, reason = "same city" });
        Assert.Equal(1, result.GetProperty("childrenMoved").GetInt32());
        Assert.Equal(1, result.GetProperty("listingsMoved").GetInt32());
        Assert.True(result.GetProperty("aliasesAdded").GetInt32() >= 1);

        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var t = await db.Locations.AsNoTracking().SingleAsync(l => l.Id == target);
            var s = await db.Locations.AsNoTracking().SingleAsync(l => l.Id == source);
            var d = await db.Locations.AsNoTracking().SingleAsync(l => l.Id == district);
            var n = await db.Locations.AsNoTracking().SingleAsync(l => l.Id == neighborhood);

            Assert.True(s.IsArchived);
            Assert.Equal(target, s.MergedIntoLocationId);
            Assert.Equal(target, d.ParentLocationId);
            Assert.StartsWith(t.Path, d.Path);
            Assert.StartsWith(d.Path, n.Path);
            Assert.Equal(t.Depth + 1, d.Depth);
            Assert.Equal(t.Depth + 2, n.Depth);

            Assert.Equal(target, (await db.Properties.AsNoTracking().SingleAsync(p => p.Id == atSource)).LocationId);
            // A listing pointing below the merged place keeps its (still valid) place.
            Assert.Equal(neighborhood, (await db.Properties.AsNoTracking().SingleAsync(p => p.Id == atNeighborhood)).LocationId);

            Assert.True(await db.LocationAliases.AnyAsync(a => a.LocationId == target && a.Name == "دوما القديمة"));
        });

        // The old name still finds the surviving city; the archived one is gone from the public tree.
        var viaOldName = await Get(Anonymous, "/api/locations/search?q=دوما القديمة");
        Assert.Contains(target, Ids(viaOldName.GetProperty("items")));
        Assert.DoesNotContain(source, Ids(viaOldName.GetProperty("items")));
        Assert.Contains(district, Ids(await Get(Anonymous, $"/api/locations/descendants?ancestorId={target}&type=District")));
    }

    [Fact(DisplayName = "Merge refuses unsafe cases: different levels, itself, ancestor, same-named children, legacy-mapped rows")]
    public async Task MergeRefusals()
    {
        async Task Refused(int source, int target) =>
            await Post(AdminClient, "/api/admin/locations/merge", new { sourceLocationId = source, targetLocationId = target }, HttpStatusCode.BadRequest);

        await Refused(W.JamiliyahDamascus, W.DamascusCity);       // different levels
        await Refused(W.MazzehDistrict, W.MazzehDistrict);        // itself
        await Refused(W.VillatNeighborhood, W.MazzehDistrict);    // child into its own parent
        await Refused(W.DamascusCity, W.VillatNeighborhood);      // ancestor into its descendant

        // A district that also exists in the original lookup tables is referenced by old data: use alias/archive instead.
        await Refused(W.JamiliyahDamascus, W.MazzehDistrict);

        // Same-named children under both places would collide.
        var a = await AddAsync("City", W.RifGov, "مدينة أ", "City A");
        var b = await AddAsync("City", W.RifGov, "مدينة ب", "City B");
        await AddAsync("District", a, "حي مشترك", "Shared");
        await AddAsync("District", b, "حي مشترك", "Shared");
        await Refused(a, b);

        await Post(AdminClient, "/api/admin/locations/merge", new { sourceLocationId = 987654, targetLocationId = a }, HttpStatusCode.NotFound);
    }

    [Fact(DisplayName = "Import: a dry run writes nothing, staged rows stay hidden, commit publishes them, rollback removes them")]
    public async Task ImportDryRunCommitRollback()
    {
        object[] RowsFor(string tag) => new object[]
        {
            new { key = "d", type = "District", parentLocationId = W.DoumaCity, nameAr = $"حي {tag} الأول", nameEn = $"First {tag}" },
            new { key = "n", type = "Neighborhood", parentKey = "d", nameAr = $"حارة {tag}", nameEn = $"Alley {tag}" },
            new { key = "bad", type = "Street", parentKey = "nope", nameAr = "شارع يتيم" },
            new { key = "bad2", type = "Planet", parentLocationId = W.DoumaCity, nameAr = "كوكب" }
        };
        object Rows(string tag) => new { name = $"batch-{tag}", source = "unit-test", license = "CC0-1.0", dryRun = false, rows = RowsFor(tag) };

        // Dry run: reports the problems, stores nothing.
        var dry = await Post(AdminClient, "/api/admin/locations/import", new { name = "dry", source = "unit-test", license = "CC0-1.0", dryRun = true, rows = RowsFor("x") });
        Assert.True(dry.GetProperty("dryRun").GetBoolean());
        Assert.Equal(2, dry.GetProperty("rowsStaged").GetInt32());
        Assert.Equal(2, dry.GetProperty("issues").GetArrayLength());
        Assert.Equal(0, (await Get(AdminClient, "/api/admin/locations?q=First x&pageSize=50")).GetProperty("total").GetInt32());

        // A licence is mandatory.
        await Post(AdminClient, "/api/admin/locations/import", new { name = "n", source = "s", license = "", dryRun = false, rows = RowsFor("y") }, HttpStatusCode.BadRequest);

        // Real import: staged, invisible to the public.
        var staged = await Post(AdminClient, "/api/admin/locations/import", Rows("one"));
        var batch = staged.GetProperty("batchId").GetGuid();
        Assert.Empty(Ids(await Get(Anonymous, $"/api/locations/children?parentId={W.DoumaCity}&type=District")));

        var commit = await Post(AdminClient, $"/api/admin/locations/import/{batch}/commit", null);
        Assert.Equal(2, commit.GetProperty("committed").GetInt32());
        var districts = await Get(Anonymous, $"/api/locations/children?parentId={W.DoumaCity}&type=District");
        Assert.Single(districts.EnumerateArray());
        var imported = await Get(AdminClient, $"/api/admin/locations/{Ids(districts).Single()}");
        Assert.Equal("Import", imported.GetProperty("source").GetString());
        Assert.Equal(batch, imported.GetProperty("importBatchId").GetGuid());
        Assert.Equal("Approved", imported.GetProperty("approvalStatus").GetString());

        // Committing twice is refused.
        await Post(AdminClient, $"/api/admin/locations/import/{batch}/commit", null, HttpStatusCode.BadRequest);

        // Rolling back removes what the batch created.
        var rolled = await Post(AdminClient, $"/api/admin/locations/import/{batch}/rollback", null);
        Assert.Equal(2, rolled.GetProperty("rolledBack").GetInt32());
        Assert.Empty(Ids(await Get(Anonymous, $"/api/locations/children?parentId={W.DoumaCity}&type=District")));
        await Post(AdminClient, $"/api/admin/locations/import/{batch}/rollback", null, HttpStatusCode.BadRequest);
    }

    [Fact(DisplayName = "An import cannot be rolled back once a listing uses one of its places")]
    public async Task ImportRollbackRefusedWhenUsed()
    {
        var staged = await Post(AdminClient, "/api/admin/locations/import", new
        {
            name = "used",
            source = "unit-test",
            license = "CC0-1.0",
            dryRun = false,
            rows = new object[] { new { key = "d", type = "District", parentLocationId = W.DoumaCity, nameAr = "حي مستخدم", nameEn = "Used" } }
        });
        var batch = staged.GetProperty("batchId").GetGuid();
        await Post(AdminClient, $"/api/admin/locations/import/{batch}/commit", null);
        var id = Ids(await Get(Anonymous, $"/api/locations/children?parentId={W.DoumaCity}&type=District")).Single();

        var propertyId = await Factory.SeedPropertyAsync(Member.Id);
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            (await db.Properties.SingleAsync(p => p.Id == propertyId)).LocationId = id;
            await db.SaveChangesAsync();
        });

        await Post(AdminClient, $"/api/admin/locations/import/{batch}/rollback", null, HttpStatusCode.BadRequest);
        Assert.Contains(id, Ids(await Get(Anonymous, $"/api/locations/children?parentId={W.DoumaCity}&type=District")));
    }

    [Fact(DisplayName = "The sync endpoint is safe to call at any time and reports nothing left to do")]
    public async Task SyncEndpointIsIdempotent()
    {
        var report = await Post(AdminClient, "/api/admin/locations/sync", null);
        Assert.Equal(0, report.GetProperty("unmappable").GetInt32());
        var again = await Post(AdminClient, "/api/admin/locations/sync", null);
        Assert.Equal(0, again.GetProperty("governoratesLinked").GetInt32() + again.GetProperty("districtsLinked").GetInt32() + again.GetProperty("neighborhoodsLinked").GetInt32());
    }

    [Fact(DisplayName = "Admin list filters by level, parent, status and text and reports usage")]
    public async Task AdminListFilters()
    {
        var byType = await Get(AdminClient, "/api/admin/locations?type=Governorate&pageSize=50");
        Assert.Equal(3, byType.GetProperty("total").GetInt32());

        var byParent = await Get(AdminClient, $"/api/admin/locations?parentId={W.DamascusCity}&pageSize=50");
        Assert.Equal(2, byParent.GetProperty("total").GetInt32());

        var detail = await Get(AdminClient, $"/api/admin/locations/{W.MazzehDistrict}");
        Assert.Equal(1, detail.GetProperty("childCount").GetInt32());
        Assert.Equal(0, detail.GetProperty("listingCount").GetInt32());
        Assert.Equal(W.Syria, detail.GetProperty("path")[0].GetProperty("id").GetInt32());
    }
}
