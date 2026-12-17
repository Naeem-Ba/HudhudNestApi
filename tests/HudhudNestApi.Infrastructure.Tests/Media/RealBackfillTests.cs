using System.Net;
using CloudinaryDotNet;
using CloudinaryDotNet.Actions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Common.Images;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Infrastructure.Media;
using HudhudNestApi.Infrastructure.Media.Backfill;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Tests.Media;

/// <summary>
/// Backfill of legacy public photos to authenticated storage (BF-xx), against a SCRATCH PostgreSQL database
/// (TEST_BACKFILL_CONNECTION_STRING, migrated, throw-away) and the SEPARATE test Cloudinary cloud (CLOUDINARY_SPIKE_*).
/// Skipped unless both exist. Every test seeds its own legacy photos and removes them afterwards.
/// </summary>
public sealed class RealBackfillTests : IAsyncLifetime
{
    private static readonly string? Conn = Environment.GetEnvironmentVariable("TEST_BACKFILL_CONNECTION_STRING");
    private static readonly string? CloudName = Environment.GetEnvironmentVariable("CLOUDINARY_SPIKE_CLOUD_NAME");
    private static readonly string? ApiKey = Environment.GetEnvironmentVariable("CLOUDINARY_SPIKE_API_KEY");
    private static readonly string? ApiSecret = Environment.GetEnvironmentVariable("CLOUDINARY_SPIKE_API_SECRET");
    private static readonly bool Enabled =
        !string.IsNullOrWhiteSpace(Conn) && !string.IsNullOrWhiteSpace(CloudName) && !string.IsNullOrWhiteSpace(ApiKey)
        && !string.IsNullOrWhiteSpace(ApiSecret) && Environment.GetEnvironmentVariable("SPIKE_CONFIRM_NOT_PROD") == "yes"
        && !string.Equals(CloudName, Environment.GetEnvironmentVariable("CLOUDINARY_PROD_CLOUD_NAME"), StringComparison.OrdinalIgnoreCase)
        && (Conn!.Contains("hudhudnest_backfill", StringComparison.Ordinal)); // only the scratch database

    public sealed class RealFactAttribute : FactAttribute
    {
        public RealFactAttribute() { if (!Enabled) Skip = "Needs the scratch database (TEST_BACKFILL_CONNECTION_STRING) and the test cloud (CLOUDINARY_SPIKE_*)."; }
    }

    private readonly string _prefix = $"hudhudnest-bf/{Guid.NewGuid():N}";
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false });
    private readonly List<Guid> _propertyIds = [];
    private readonly List<Guid> _listingIds = [];
    private Cloudinary _cld = null!;
    private AppDbContext _db = null!;
    private CloudinaryImageDeliveryService _delivery = null!;
    private ListingImageBackfill _runner = null!;

    public Task InitializeAsync()
    {
        if (!Enabled) return Task.CompletedTask;
        AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
        _cld = new Cloudinary(new Account(CloudName, ApiKey, ApiSecret));
        _db = NewDb();
        var cloud = Options.Create(new CloudinaryOptions { CloudName = CloudName!, ApiKey = ApiKey!, ApiSecret = ApiSecret! });
        var monitor = new Monitor<ImageDeliveryOptions>(new ImageDeliveryOptions { Enabled = true, WatermarkVersion = "v1" });
        _delivery = new CloudinaryImageDeliveryService(cloud, monitor);
        _runner = new ListingImageBackfill(_db, cloud, _delivery, monitor, _http, NullLogger<ListingImageBackfill>.Instance);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (!Enabled) return;
        if (_skipCleanup) { await _db.DisposeAsync(); _http.Dispose(); return; }
        foreach (var t in new[] { "authenticated", "upload", "private" })
        {
            try { await _cld.DeleteResourcesAsync(new DelResParams { Prefix = _prefix, Type = t }); } catch { /* best effort */ }
        }
        await using (var db = NewDb())
        {
            await db.PropertyImages.IgnoreQueryFilters().Where(i => i.PublicId.StartsWith(_prefix)).ExecuteDeleteAsync();
            await db.ShortStayListingPhotos.IgnoreQueryFilters().Where(i => i.PublicId.StartsWith(_prefix)).ExecuteDeleteAsync();
            await db.Properties.IgnoreQueryFilters().Where(p => _propertyIds.Contains(p.Id)).ExecuteDeleteAsync();
            await db.ShortStayListings.IgnoreQueryFilters().Where(p => _listingIds.Contains(p.Id)).ExecuteDeleteAsync();
        }
        await _db.DisposeAsync();
        _http.Dispose();
    }

    private static AppDbContext NewDb() => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Conn).Options);
    private static string Fixture(string n) => Path.Combine(AppContext.BaseDirectory, "Media", "Fixtures", n);

    /// <summary>Uploads a legacy PUBLIC original (as every photo was stored before the watermark work) and returns its stored reference.</summary>
    private async Task<(string Url, string PublicId)> LegacyAsync(string name, string fixture = "orient-1.jpg")
    {
        await using var fs = File.OpenRead(Fixture(fixture));
        var r = await _cld.UploadAsync(new ImageUploadParams { File = new FileDescription(fixture, fs), PublicId = $"{_prefix}/{name}", Type = "upload", Overwrite = false });
        Assert.Null(r.Error?.Message);
        return (r.SecureUrl.AbsoluteUri, r.PublicId);
    }

    private async Task<List<(Guid Id, string Table, string PublicId, string OldUrl)>> SeedAsync(int propertyPhotos, int shortStayPhotos, string fixture = "orient-1.jpg")
    {
        var rows = new List<(Guid, string, string, string)>();
        await _db.Database.OpenConnectionAsync();
        await _db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica"); // scratch DB only: seed without the whole user/lookup graph

        var property = Property.Create("شقة تجريبية", "وصف كافٍ للإعلان التجريبي", Guid.NewGuid(), ListingType.ForSale);
        for (var i = 0; i < propertyPhotos; i++)
        {
            var (url, id) = await LegacyAsync($"p{i:D3}", fixture);
            var img = new PropertyImage { PropertyId = property.Id, Url = url, PublicId = id, IsMain = i == 0, SortOrder = i };
            property.Images.Add(img);
            rows.Add((img.Id, "PropertyImages", id, url));
        }
        _db.Properties.Add(property);
        _propertyIds.Add(property.Id);

        if (shortStayPhotos > 0)
        {
            var listing = ShortStayListing.Create(Guid.NewGuid(), 1, "إقامة تجريبية", "وصف", 2, 1, 1, new TimeOnly(14, 0), new TimeOnly(11, 0), 52.5m, 13.4m);
            for (var i = 0; i < shortStayPhotos; i++)
            {
                var (url, id) = await LegacyAsync($"s{i:D3}", fixture);
                var ph = new ShortStayListingPhoto { ShortStayListingId = listing.Id, Url = url, PublicId = id, IsMain = i == 0, SortOrder = i };
                listing.Photos.Add(ph);
                rows.Add((ph.Id, "ShortStayListingPhotos", id, url));
            }
            _db.ShortStayListings.Add(listing);
            _listingIds.Add(listing.Id);
        }

        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return rows;
    }

    private async Task<string> UrlAsync(string table, Guid id)
        => table == "PropertyImages"
            ? await _db.PropertyImages.AsNoTracking().Where(i => i.Id == id).Select(i => i.Url).SingleAsync()
            : await _db.ShortStayListingPhotos.AsNoTracking().Where(i => i.Id == id).Select(i => i.Url).SingleAsync();

    private async Task<HttpStatusCode> Status(string url)
    {
        using var req = new HttpRequestMessage(System.Net.Http.HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Accept", "image/jpeg");
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
        return res.StatusCode;
    }

    private ListingImageBackfillOptions Opts(bool apply, int max = 0, bool retire = false, string? prefix = null, int perMinute = 600)
        => new() { Apply = apply, MaxImages = max, MaxPerMinute = perMinute, BatchSize = 10, MaxAttempts = 2, PublicIdPrefix = prefix ?? _prefix, RetireLegacy = retire };

    [RealFact(DisplayName = "BF-01 dry run changes nothing in the database or the cloud")]
    public async Task DryRun_ChangesNothing()
    {
        var rows = await SeedAsync(3, 2);
        var s = await _runner.RunAsync(Opts(apply: false));
        Assert.False(s.Applied);
        Assert.Equal(5, s.Candidates);
        Assert.Equal(0, s.Migrated);
        foreach (var r in rows) Assert.Equal(r.OldUrl, await UrlAsync(r.Table, r.Id));
        var auth = await _cld.ListResourcesAsync(new ListResourcesByPrefixParams { Prefix = _prefix, Type = "authenticated", MaxResults = 10 });
        Assert.Empty(auth.Resources ?? []);
    }

    [RealFact(DisplayName = "BF-02 apply: every photo is copied, verified and switched; signed derivatives open, originals do not; rerun is a no-op")]
    public async Task Apply_MigratesEverything_AndIsIdempotent()
    {
        var rows = await SeedAsync(8, 4);
        var s = await _runner.RunAsync(Opts(apply: true));
        Assert.Equal(12, s.Candidates);
        Assert.Equal(12, s.Migrated);
        Assert.Equal(0, s.Failed);

        foreach (var r in rows)
        {
            var now = await UrlAsync(r.Table, r.Id);
            Assert.Contains("/image/authenticated/", now);
            Assert.DoesNotContain("s--", now);
            Assert.True(_delivery.IsManaged(now));
            Assert.Equal(HttpStatusCode.Unauthorized, await Status(now));
            Assert.Equal(HttpStatusCode.OK, await Status(_delivery.GetUrl(now, r.PublicId, 800)!));
            Assert.Equal(HttpStatusCode.OK, await Status(r.OldUrl)); // the public copy is kept until retired
        }
        // all four widths for one photo
        var one = rows[0];
        foreach (var w in ImageDeliveryDefaults.Widths)
            Assert.Equal(HttpStatusCode.OK, await Status(_delivery.GetUrl(await UrlAsync(one.Table, one.Id), one.PublicId, w)!));

        var again = await _runner.RunAsync(Opts(apply: true));
        Assert.Equal(0, again.Candidates);
    }

    [RealFact(DisplayName = "BF-03 a limited run stops at the limit and a second run resumes with the rest")]
    public async Task LimitedRun_Resumes()
    {
        await SeedAsync(6, 0);
        var first = await _runner.RunAsync(Opts(apply: true, max: 2));
        Assert.Equal(2, first.Migrated);
        var second = await _runner.RunAsync(Opts(apply: true));
        Assert.Equal(4, second.Migrated);
        Assert.Equal(0, (await _runner.RunAsync(Opts(apply: true))).Candidates);
    }

    [RealFact(DisplayName = "BF-04 a missing public original and an out-of-limits image fail without touching their rows")]
    public async Task Failures_LeaveRowsUntouched()
    {
        var rows = await SeedAsync(2, 0);
        // 1) public original deleted behind our back
        await _cld.DestroyAsync(new DeletionParams(rows[0].PublicId) { Type = "upload", Invalidate = true });
        // 2) an image below the minimum side
        var (tinyUrl, tinyId) = await LegacyAsync("tiny", "tiny.png");
        await using (var db = NewDb())
        {
            var img = await db.PropertyImages.FirstAsync(i => i.Id == rows[1].Id);
            img.Url = tinyUrl; img.PublicId = tinyId; await db.SaveChangesAsync();
        }

        var s = await _runner.RunAsync(Opts(apply: true));
        Assert.Equal(2, s.Failed);
        Assert.Equal(0, s.Migrated);
        Assert.Equal(rows[0].OldUrl, await UrlAsync(rows[0].Table, rows[0].Id));
        Assert.Equal(tinyUrl, await UrlAsync(rows[1].Table, rows[1].Id));
        var auth = await _cld.ListResourcesAsync(new ListResourcesByPrefixParams { Prefix = _prefix, Type = "authenticated", MaxResults = 10 });
        Assert.Empty(auth.Resources ?? []); // nothing half-created
    }

    [RealFact(DisplayName = "BF-05 retire: the public copy goes only after the row points at the verified authenticated copy")]
    public async Task Retire_RemovesThePublicCopy_Afterwards()
    {
        var rows = await SeedAsync(2, 0);
        var s = await _runner.RunAsync(Opts(apply: true, retire: true));
        Assert.Equal(2, s.Migrated);
        Assert.Equal(2, s.Retired);
        foreach (var r in rows)
        {
            var pub = await _cld.GetResourceAsync(new GetResourceParams(r.PublicId) { Type = "upload" });
            Assert.True(pub.StatusCode == HttpStatusCode.NotFound || pub.Error is not null, "public copy still exists");
            Assert.Equal(HttpStatusCode.OK, await Status(_delivery.GetUrl(await UrlAsync(r.Table, r.Id), r.PublicId, 480)!));
        }
    }

    [RealFact(DisplayName = "BF-06 transformed or foreign URLs are skipped with a reason, not guessed")]
    public async Task UnknownShapes_AreSkipped()
    {
        var rows = await SeedAsync(2, 0);
        await using (var db = NewDb())
        {
            var a = await db.PropertyImages.FirstAsync(i => i.Id == rows[0].Id);
            a.Url = a.Url.Replace("/image/upload/", "/image/upload/c_fill,w_100/");
            var b = await db.PropertyImages.FirstAsync(i => i.Id == rows[1].Id);
            b.Url = b.Url.Replace($"/{CloudName}/", "/some-other-cloud/");
            await db.SaveChangesAsync();
        }
        var s = await _runner.RunAsync(Opts(apply: true));
        Assert.Equal(2, s.Candidates);
        Assert.Equal(2, s.Skipped);
        Assert.Equal(0, s.Migrated);
    }

    [RealFact(DisplayName = "BF-07 a stale authenticated asset with different bytes fails verification and is not deleted")]
    public async Task ExistingDifferentAsset_IsNotOverwrittenOrDeleted()
    {
        var rows = await SeedAsync(1, 0);
        await using (var fs = File.OpenRead(Fixture("other.jpg")))
        {
            var up = await _cld.UploadAsync(new ImageUploadParams { File = new FileDescription("o.jpg", fs), PublicId = rows[0].PublicId, Type = "authenticated", Overwrite = false });
            Assert.Null(up.Error?.Message);
        }
        var s = await _runner.RunAsync(Opts(apply: true));
        Assert.Equal(1, s.Failed);
        Assert.Equal(rows[0].OldUrl, await UrlAsync(rows[0].Table, rows[0].Id));
        var stillThere = await _cld.GetResourceAsync(new GetResourceParams(rows[0].PublicId) { Type = "authenticated" });
        Assert.Null(stillThere.Error?.Message);
    }

    [RealFact(DisplayName = "BF-08 the public-id prefix keeps a run inside its own folder")]
    public async Task Prefix_IsolatesTheRun()
    {
        var rows = await SeedAsync(2, 0);
        var s = await _runner.RunAsync(Opts(apply: true, prefix: "hudhudnest-bf/no-such-folder"));
        Assert.Equal(0, s.Candidates);
        Assert.Equal(rows[0].OldUrl, await UrlAsync(rows[0].Table, rows[0].Id));
    }

    [RealFact(DisplayName = "BF-09 the report carries the old and new reference of each migrated photo and no signature, key or secret")]
    public async Task Report_HasRestoreInformation_AndNoSecrets()
    {
        var rows = await SeedAsync(2, 0);
        var report = Path.Combine(Path.GetTempPath(), $"bf-{Guid.NewGuid():N}.jsonl");
        try
        {
            var s = await _runner.RunAsync(Opts(apply: true) with { ReportPath = report });
            Assert.Equal(2, s.Migrated);
            var text = await File.ReadAllTextAsync(report);
            foreach (var r in rows)
            {
                Assert.Contains(r.OldUrl, text);
                Assert.Contains(await UrlAsync(r.Table, r.Id), text);
            }
            Assert.DoesNotContain("s--", text);
            Assert.DoesNotContain(ApiSecret!, text);
            Assert.DoesNotContain(ApiKey!, text);
        }
        finally { File.Delete(report); }
    }

    [RealFact(DisplayName = "BF-10 retire keeps the public copy that a social post still points at, and retires the others")]
    public async Task Retire_KeepsAPublicCopy_ThatIsStillReferenced()
    {
        var rows = await SeedAsync(2, 0);
        await _db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica");
        var content = HudhudNestApi.Domain.SocialDistribution.Entities.SocialPostContent.Create(
            Guid.NewGuid(), HudhudNestApi.Domain.SocialDistribution.Enums.SocialPlatform.Facebook, "عنوان", "نص المنشور",
            rows[0].OldUrl, "https://hudhudnest.com/property/1", null, "ar");
        _db.SocialPostContents.Add(content);
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        try
        {
            var s = await _runner.RunAsync(Opts(apply: true, retire: true));
            Assert.Equal(2, s.Migrated);
            Assert.Equal(1, s.Retired);
            var kept = await _cld.GetResourceAsync(new GetResourceParams(rows[0].PublicId) { Type = "upload" });
            Assert.Null(kept.Error?.Message);
            var gone = await _cld.GetResourceAsync(new GetResourceParams(rows[1].PublicId) { Type = "upload" });
            Assert.True(gone.StatusCode == HttpStatusCode.NotFound || gone.Error is not null, "the unreferenced public copy should be retired");
            // both rows deliver through the authenticated copy
            foreach (var r in rows) Assert.Equal(HttpStatusCode.OK, await Status(_delivery.GetUrl(await UrlAsync(r.Table, r.Id), r.PublicId, 480)!));
        }
        finally
        {
            await using var db = NewDb();
            await db.SocialPostContents.IgnoreQueryFilters().Where(c => c.Id == content.Id).ExecuteDeleteAsync();
        }
    }

    [RealFact(DisplayName = "BF-11 restore from the report puts rows back on their public copy; it refuses a retired one and a changed row, and deletes nothing")]
    public async Task Restore_UndoesAMigration_FromItsReport()
    {
        var rows = await SeedAsync(4, 0);
        var report = Path.Combine(Path.GetTempPath(), $"bf-{Guid.NewGuid():N}.jsonl");
        try
        {
            Assert.Equal(4, (await _runner.RunAsync(Opts(apply: true) with { ReportPath = report })).Migrated);

            // one public copy is retired afterwards, one row is changed by someone else after the migration
            var destroyed = await _cld.DestroyAsync(new DeletionParams(rows[0].PublicId) { Type = "upload", Invalidate = true });
            Assert.True(destroyed.Result == "ok", $"destroy answered '{destroyed.Result}' / {destroyed.Error?.Message}");
            await _db.PropertyImages.Where(i => i.Id == rows[1].Id).ExecuteUpdateAsync(x => x.SetProperty(i => i.Url, "https://example.invalid/other.jpg"));

            var dry = await _runner.RestoreFromReportAsync(report, apply: false);
            Assert.Equal(4, dry.Candidates);
            Assert.Equal(0, dry.Migrated);
            Assert.NotEqual(rows[2].OldUrl, await UrlAsync(rows[2].Table, rows[2].Id));

            var seen = new List<string>();
            var done = await _runner.RestoreFromReportAsync(report, apply: true, i => seen.Add($"{i.Id}={i.Outcome}"));
            var expectedIds = string.Join(", ", rows.Select((r, n) => $"row{n}={r.Id}"));
            Assert.True(done.Migrated == 2, $"restored {done.Migrated}; {string.Join(" | ", seen)}; {expectedIds}");   // rows 2 and 3
            Assert.Equal(1, done.Failed);     // row 0: the public copy is gone
            Assert.Equal(1, done.Skipped);    // row 1: no longer holds the migrated reference
            Assert.Equal(rows[2].OldUrl, await UrlAsync(rows[2].Table, rows[2].Id));
            Assert.Equal(rows[3].OldUrl, await UrlAsync(rows[3].Table, rows[3].Id));
            Assert.NotEqual(rows[0].OldUrl, await UrlAsync(rows[0].Table, rows[0].Id));
            Assert.Equal("https://example.invalid/other.jpg", await UrlAsync(rows[1].Table, rows[1].Id));

            // restored rows answer 200 on their public URL again, and the authenticated copies were not touched
            Assert.Equal(HttpStatusCode.OK, await Status(rows[2].OldUrl));
            var auth = await _cld.GetResourceAsync(new GetResourceParams(rows[2].PublicId) { Type = "authenticated" });
            Assert.Null(auth.Error?.Message);
        }
        finally { File.Delete(report); }
    }

    // Used by hand to prepare the 50-photo run with the CLI: HUDHUDNEST_BACKFILL_SEED=<file>; nothing is cleaned afterwards
    // except by ops/watermark/cleanup-test-folder.mjs.
    [Fact]
    public async Task Seed_FiftyPhotos_ForTheCli()
    {
        var file = Environment.GetEnvironmentVariable("HUDHUDNEST_BACKFILL_SEED");
        if (!Enabled || string.IsNullOrWhiteSpace(file)) return;
        await SeedAsync(40, 10);
        await File.WriteAllTextAsync(file, _prefix);
        _propertyIds.Clear(); _listingIds.Clear(); // keep the rows
        _skipCleanup = true;
    }

    private bool _skipCleanup;

    private sealed class Monitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
