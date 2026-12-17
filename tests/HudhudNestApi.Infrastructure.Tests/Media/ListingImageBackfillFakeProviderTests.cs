using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Domain.SocialDistribution.Entities;
using HudhudNestApi.Domain.SocialDistribution.Enums;
using HudhudNestApi.Infrastructure.Media;
using HudhudNestApi.Infrastructure.Media.Backfill;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Tests.Media.Fakes;

namespace HudhudNestApi.Infrastructure.Tests.Media;

/// <summary>
/// The backfill runner (FB-xx), in CI: the real runner, the real Cloudinary SDK and the real URL signing, against a local
/// stand-in of the provider (no network, no credentials) and the migrated test PostgreSQL database. The opt-in RealBackfillTests
/// (BF-xx) repeat the main paths against the real separate test cloud; these cover every branch, including the failure ones that
/// cannot be provoked on a real cloud. Skipped only when no test database is configured.
/// </summary>
public sealed class ListingImageBackfillFakeProviderTests : IAsyncLifetime
{
    private static readonly string? Conn = Environment.GetEnvironmentVariable("TEST_POSTGRES_CONNECTION_STRING");

    public sealed class DbFactAttribute : FactAttribute
    {
        public DbFactAttribute() { if (string.IsNullOrWhiteSpace(Conn)) Skip = "Needs the migrated test database (TEST_POSTGRES_CONNECTION_STRING)."; }
    }

    private readonly string _prefix = $"hudhudnest-fake/{Guid.NewGuid():N}";
    private readonly FakeCloudinaryProvider _provider = new();
    private readonly List<Guid> _propertyIds = [];
    private readonly List<Guid> _listingIds = [];
    private readonly List<Guid> _publicationIds = [];
    private int _seq;
    private HttpClient _http = null!;
    private AppDbContext _db = null!;
    private ListingImageBackfill _runner = null!;
    private CloudinaryImageDeliveryService _delivery = null!;
    private readonly string _report = Path.Combine(Path.GetTempPath(), $"fb-{Guid.NewGuid():N}.jsonl");

    private static string Fixture(string n) => Path.Combine(AppContext.BaseDirectory, "Media", "Fixtures", n);
    private static AppDbContext NewDb() => new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(Conn).Options);

    public Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(Conn)) return Task.CompletedTask;
        AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
        _http = new HttpClient(_provider.Delivery);
        _db = NewDb();
        var cloud = Options.Create(new CloudinaryOptions { CloudName = FakeCloudinaryProvider.Cloud, ApiKey = "123456789012345", ApiSecret = "fake_secret_for_tests_only_0000" });
        var monitor = new Monitor<ImageDeliveryOptions>(new ImageDeliveryOptions { Enabled = true, WatermarkVersion = "v1" });
        _delivery = new CloudinaryImageDeliveryService(cloud, monitor);
        _runner = new ListingImageBackfill(_db, cloud, _delivery, monitor, _http, NullLogger<ListingImageBackfill>.Instance, _provider.BaseAddress);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _provider.Dispose();
        File.Delete(_report);
        if (string.IsNullOrWhiteSpace(Conn)) return;
        await using (var db = NewDb())
        {
            await db.PropertyImages.IgnoreQueryFilters().Where(i => i.PublicId.StartsWith(_prefix)).ExecuteDeleteAsync();
            await db.ShortStayListingPhotos.IgnoreQueryFilters().Where(i => i.PublicId.StartsWith(_prefix)).ExecuteDeleteAsync();
            await db.SocialPostContents.IgnoreQueryFilters().Where(c => _publicationIds.Contains(c.PublicationId)).ExecuteDeleteAsync();
            await db.Properties.IgnoreQueryFilters().Where(p => _propertyIds.Contains(p.Id)).ExecuteDeleteAsync();
            await db.ShortStayListings.IgnoreQueryFilters().Where(p => _listingIds.Contains(p.Id)).ExecuteDeleteAsync();
        }
        await _db.DisposeAsync();
        _http.Dispose();
    }

    private sealed record Seeded(Guid Id, string Table, string PublicId, string OldUrl);

    private async Task<List<Seeded>> SeedAsync(int propertyPhotos, int shortStayPhotos, string fixture = "orient-1.jpg")
    {
        var rows = new List<Seeded>();
        _seq++;
        await _db.Database.OpenConnectionAsync();
        await _db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica"); // seed without the whole user/lookup graph (test database only)
        var bytes = await File.ReadAllBytesAsync(Fixture(fixture));

        var property = Property.Create("شقة تجريبية", "وصف كافٍ للإعلان التجريبي", Guid.NewGuid(), ListingType.ForSale);
        for (var i = 0; i < propertyPhotos; i++)
        {
            var id = $"{_prefix}/p{_seq}-{i:D3}";
            _provider.AddPublic(id, bytes);
            var img = new PropertyImage { PropertyId = property.Id, Url = _provider.PublicUrl(id), PublicId = id, IsMain = i == 0, SortOrder = i };
            property.Images.Add(img);
            rows.Add(new(img.Id, "PropertyImages", id, img.Url));
        }
        if (propertyPhotos > 0) { _db.Properties.Add(property); _propertyIds.Add(property.Id); }

        if (shortStayPhotos > 0)
        {
            var listing = ShortStayListing.Create(Guid.NewGuid(), 1, "إقامة تجريبية", "وصف", 2, 1, 1, new TimeOnly(14, 0), new TimeOnly(11, 0), 52.5m, 13.4m);
            for (var i = 0; i < shortStayPhotos; i++)
            {
                var id = $"{_prefix}/s{_seq}-{i:D3}";
                _provider.AddPublic(id, bytes);
                var ph = new ShortStayListingPhoto { ShortStayListingId = listing.Id, Url = _provider.PublicUrl(id), PublicId = id, IsMain = i == 0, SortOrder = i };
                listing.Photos.Add(ph);
                rows.Add(new(ph.Id, "ShortStayListingPhotos", id, ph.Url));
            }
            _db.ShortStayListings.Add(listing);
            _listingIds.Add(listing.Id);
        }
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return rows;
    }

    private async Task<string> UrlAsync(Seeded r)
        => r.Table == "PropertyImages"
            ? await _db.PropertyImages.AsNoTracking().Where(i => i.Id == r.Id).Select(i => i.Url).SingleAsync()
            : await _db.ShortStayListingPhotos.AsNoTracking().Where(i => i.Id == r.Id).Select(i => i.Url).SingleAsync();

    private ListingImageBackfillOptions Opts(bool apply, int max = 0, bool retire = false, int attempts = 2)
        => new() { Apply = apply, MaxImages = max, MaxPerMinute = 600, BatchSize = 3, MaxAttempts = attempts, PublicIdPrefix = _prefix, RetireLegacy = retire, ReportPath = _report };

    private static List<BackfillItem> Collect(out Action<BackfillItem> sink) { var l = new List<BackfillItem>(); sink = l.Add; return l; }

    [DbFact(DisplayName = "FB-01 dry run lists the candidates and touches neither the database nor the provider")]
    public async Task DryRun_ChangesNothing()
    {
        var rows = await SeedAsync(3, 2);
        var items = Collect(out var sink);
        var s = await _runner.RunAsync(Opts(apply: false), sink);
        Assert.False(s.Applied);
        Assert.Equal(5, s.Candidates);
        Assert.Equal(5, s.Skipped);
        Assert.Equal(0, s.Migrated);
        Assert.All(items, i => Assert.Equal("dry-run", i.Outcome));
        foreach (var r in rows) Assert.Equal(r.OldUrl, await UrlAsync(r));
        Assert.Empty(_provider.Calls);
    }

    [DbFact(DisplayName = "FB-02 apply copies, verifies and switches every row; the stored reference is unsigned; a rerun finds nothing; the report has old and new, no secret")]
    public async Task Apply_MigratesAndIsIdempotent()
    {
        var rows = await SeedAsync(4, 3);
        var s = await _runner.RunAsync(Opts(apply: true));
        Assert.Equal(7, s.Migrated);
        Assert.Equal(0, s.Failed);
        Assert.Equal(0, s.Retired);
        foreach (var r in rows)
        {
            var now = await UrlAsync(r);
            Assert.Contains("/image/authenticated/", now);
            Assert.DoesNotContain("/s--", now);
            Assert.True(_provider.Assets.ContainsKey(("authenticated", r.PublicId)));
            Assert.True(_provider.Assets.ContainsKey(("upload", r.PublicId)), "the public copy stays until it is retired");
            Assert.Contains(r.OldUrl, File.ReadAllText(_report));
        }
        // the eager 480 watermark derivative was requested with the upload
        Assert.All(_provider.UploadFields, f => { Assert.Equal("authenticated", f["type"]); Assert.Contains("wm_v1_w480", f["eager"]); Assert.Equal("false", f["overwrite"]); });
        var text = File.ReadAllText(_report);
        Assert.DoesNotContain("s--", text);
        Assert.DoesNotContain("fake_secret_for_tests_only_0000", text);
        Assert.Contains("\"summary\"", text);

        var again = await _runner.RunAsync(Opts(apply: true));
        Assert.Equal(0, again.Candidates);
    }

    [DbFact(DisplayName = "FB-03 a limited run stops at the limit and the next run resumes with the rest")]
    public async Task Limit_And_Resume()
    {
        await SeedAsync(5, 0);
        var first = await _runner.RunAsync(Opts(apply: true, max: 2));
        Assert.Equal(2, first.Migrated);
        var second = await _runner.RunAsync(Opts(apply: true));
        Assert.Equal(3, second.Migrated);
    }

    [DbFact(DisplayName = "FB-04 a transient provider error is retried; a refusal is not; giving up leaves the row alone")]
    public async Task Retry_Refusal_AndGiveUp()
    {
        var rows = await SeedAsync(1, 0);
        _provider.UploadBehavior = n => n == 1 ? (503, "busy") : null;
        var items = Collect(out var sink);
        var s = await _runner.RunAsync(Opts(apply: true), sink);
        Assert.Equal(1, s.Migrated);
        Assert.Equal(2, items.Single().Attempts);
        Assert.Contains("/image/authenticated/", await UrlAsync(rows[0]));

        var rows2 = await SeedAsync(1, 0);
        _provider.UploadBehavior = _ => (400, "Invalid transformation");
        var refused = Collect(out var sink2);
        var s2 = await _runner.RunAsync(Opts(apply: true), sink2);
        Assert.Equal(1, s2.Failed);
        Assert.Equal(1, refused.Single().Attempts);
        Assert.Contains("upload refused", refused.Single().Detail);
        Assert.Equal(rows2[0].OldUrl, await UrlAsync(rows2[0]));

        _provider.UploadBehavior = _ => (500, "down");
        var gaveUp = Collect(out var sink3);
        var s3 = await _runner.RunAsync(Opts(apply: true), sink3);
        Assert.Equal(1, s3.Failed);
        Assert.Contains("gave up after 2 attempts", gaveUp.Single().Detail);
        Assert.Equal(rows2[0].OldUrl, await UrlAsync(rows2[0]));
        Assert.True(s3.AnyFailed);
    }

    [DbFact(DisplayName = "FB-05 a failed verification removes the copy that this run created and leaves the row on its public URL")]
    public async Task Verification_Failures_RemoveTheNewCopy()
    {
        var a = await SeedAsync(1, 0);
        _provider.Delivery.SignedDerivativeStatus = HttpStatusCode.NotFound;
        var items = Collect(out var sink);
        Assert.Equal(1, (await _runner.RunAsync(Opts(apply: true), sink)).Failed);
        Assert.Contains("signed derivative answered 404", items.Single().Detail);
        Assert.False(_provider.Assets.ContainsKey(("authenticated", a[0].PublicId)));
        Assert.Equal(a[0].OldUrl, await UrlAsync(a[0]));

        _provider.Delivery.SignedDerivativeStatus = null;
        _provider.Delivery.UnsignedOriginalStatus = HttpStatusCode.OK;     // the original would be public: must never be accepted
        var items2 = Collect(out var sink2);
        Assert.Equal(1, (await _runner.RunAsync(Opts(apply: true), sink2)).Failed);
        Assert.Contains("unsigned original answered 200, expected 401", items2.Single().Detail);
        Assert.False(_provider.Assets.ContainsKey(("authenticated", a[0].PublicId)));
        Assert.Equal(a[0].OldUrl, await UrlAsync(a[0]));
    }

    [DbFact(DisplayName = "FB-06 an authenticated asset that already exists with other bytes fails verification and is not deleted")]
    public async Task ExistingAssetWithOtherBytes_IsKept()
    {
        var a = await SeedAsync(1, 0);
        _provider.Assets[("authenticated", a[0].PublicId)] = await File.ReadAllBytesAsync(Fixture("other.jpg"));
        var items = Collect(out var sink);
        Assert.Equal(1, (await _runner.RunAsync(Opts(apply: true), sink)).Failed);
        Assert.Contains("bytes differ", items.Single().Detail);
        Assert.True(_provider.Assets.ContainsKey(("authenticated", a[0].PublicId)));
        Assert.Equal(a[0].OldUrl, await UrlAsync(a[0]));
    }

    [DbFact(DisplayName = "FB-07 a missing original, a huge original, an out-of-limits image and a download that keeps failing leave their rows alone")]
    public async Task BadOriginals_AreRefusedBeforeAnythingIsWritten()
    {
        var missing = await SeedAsync(1, 0);
        _provider.Assets.Remove(("upload", missing[0].PublicId));
        var i1 = Collect(out var s1);
        Assert.Equal(1, (await _runner.RunAsync(Opts(apply: true), s1)).Failed);
        Assert.Contains("404", i1.Single().Detail);

        var huge = await SeedAsync(1, 0);
        _provider.Delivery.DeclaredLength = 26_000_000;
        var i2 = Collect(out var s2);
        await _runner.RunAsync(Opts(apply: true), s2);
        Assert.Contains("larger than 25 MB", i2.Single(i => i.Id == huge[0].Id).Detail);
        _provider.Delivery.DeclaredLength = null;

        var tiny = await SeedAsync(1, 0, "tiny.png");
        var i3 = Collect(out var s3);
        await _runner.RunAsync(Opts(apply: true), s3);
        Assert.Contains("image limits", i3.Single(i => i.Id == tiny[0].Id).Detail);

        _provider.Delivery.DownloadStatus = _ => HttpStatusCode.ServiceUnavailable;
        var flaky = await SeedAsync(1, 0);
        var i4 = Collect(out var s4);
        await _runner.RunAsync(Opts(apply: true), s4);
        Assert.Contains("gave up", i4.Single(i => i.Id == flaky[0].Id).Detail);
        _provider.Delivery.DownloadStatus = null;

        Assert.DoesNotContain(_provider.Calls, c => c.StartsWith("upload:", StringComparison.Ordinal) && c.Contains(tiny[0].PublicId));
        Assert.Equal(missing[0].OldUrl, await UrlAsync(missing[0]));
        Assert.Equal(tiny[0].OldUrl, await UrlAsync(tiny[0]));
    }

    [DbFact(DisplayName = "FB-08 transformed URLs, another cloud's URLs and rows without a provider id are skipped with a reason")]
    public async Task UnknownShapes_AreSkipped()
    {
        var rows = await SeedAsync(3, 0);
        await using (var db = NewDb())
        {
            var a = await db.PropertyImages.FirstAsync(i => i.Id == rows[0].Id);
            a.Url = a.Url.Replace("/image/upload/", "/image/upload/c_fill,w_100/");
            var b = await db.PropertyImages.FirstAsync(i => i.Id == rows[1].Id);
            b.Url = b.Url.Replace($"/{FakeCloudinaryProvider.Cloud}/", "/some-other-cloud/");
            var c = await db.PropertyImages.FirstAsync(i => i.Id == rows[2].Id);
            c.PublicId = string.Empty;
            await db.SaveChangesAsync();
        }
        // the empty provider id no longer matches the prefix filter, so only two rows are candidates; the third is checked directly
        var items = Collect(out var sink);
        var s = await _runner.RunAsync(Opts(apply: true), sink);
        Assert.Equal(2, s.Candidates);
        Assert.Equal(2, s.Skipped);
        Assert.Contains(items, i => i.Detail!.Contains("transformed or unknown"));
        Assert.Contains(items, i => i.Detail!.Contains("another cloud"));
        Assert.Empty(_provider.Calls);
    }

    [DbFact(DisplayName = "FB-09 a row changed while it was being migrated is not overwritten; the copy stays for the next run")]
    public async Task OptimisticUpdate_LeavesAChangedRow()
    {
        var a = await SeedAsync(1, 0);
        _provider.AfterUpload = (_, _) =>
        {
            using var db = NewDb();
            db.PropertyImages.Where(i => i.Id == a[0].Id).ExecuteUpdate(x => x.SetProperty(i => i.Url, "https://example.invalid/changed.jpg"));
        };
        var items = Collect(out var sink);
        Assert.Equal(1, (await _runner.RunAsync(Opts(apply: true), sink)).Failed);
        Assert.Contains("row changed while", items.Single().Detail);
        Assert.Equal("https://example.invalid/changed.jpg", await UrlAsync(a[0]));
        Assert.True(_provider.Assets.ContainsKey(("authenticated", a[0].PublicId)));
    }

    [DbFact(DisplayName = "FB-10 retire removes only public copies that nothing else points at; a social post or a failed delete keeps it")]
    public async Task Retire_Rules()
    {
        var rows = await SeedAsync(3, 0);
        await _db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica");
        var publication = Guid.NewGuid();
        _publicationIds.Add(publication);
        _db.SocialPostContents.Add(SocialPostContent.Create(publication, SocialPlatform.Facebook, "عنوان", "نص المنشور", rows[0].OldUrl, "https://hudhudnest.com/property/1", null, "ar"));
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var items = Collect(out var sink);
        var s = await _runner.RunAsync(Opts(apply: true, retire: true), sink);
        Assert.Equal(3, s.Migrated);
        Assert.Equal(2, s.Retired);
        Assert.True(_provider.Assets.ContainsKey(("upload", rows[0].PublicId)));
        Assert.False(_provider.Assets.ContainsKey(("upload", rows[1].PublicId)));
        Assert.False(_provider.Assets.ContainsKey(("upload", rows[2].PublicId)));
        Assert.Contains(items, i => i.Detail!.Contains("a social post"));

        // a delete the provider refuses is reported, the row stays migrated
        var more = await SeedAsync(1, 0);
        _provider.DestroyAnswersError = true;
        var items2 = Collect(out var sink2);
        var s2 = await _runner.RunAsync(Opts(apply: true, retire: true), sink2);
        Assert.Equal(1, s2.Migrated);
        Assert.Equal(0, s2.Retired);
        Assert.Contains("could NOT be retired", items2.Single(i => i.Id == more[0].Id).Detail);
        Assert.Contains("/image/authenticated/", await UrlAsync(more[0]));
    }

    [DbFact(DisplayName = "FB-11 two rows that share one public reference: the public copy goes only after both point at the authenticated copy")]
    public async Task Retire_SharedReference()
    {
        var rows = await SeedAsync(2, 0);
        await using (var db = NewDb())
        {
            var b = await db.PropertyImages.FirstAsync(i => i.Id == rows[1].Id);
            b.Url = rows[0].OldUrl; b.PublicId = rows[0].PublicId;
            await db.SaveChangesAsync();
        }
        var s = await _runner.RunAsync(Opts(apply: true, retire: true));
        Assert.Equal(2, s.Migrated);
        Assert.Equal(1, s.Retired);
        Assert.False(_provider.Assets.ContainsKey(("upload", rows[0].PublicId)));
        Assert.Contains("/image/authenticated/", await UrlAsync(rows[0]));
        Assert.Contains("/image/authenticated/", await UrlAsync(rows[1]));
    }

    [DbFact(DisplayName = "FB-12 restore from the report: dry run changes nothing; apply restores; a retired or a changed row is refused")]
    public async Task Restore_FromReport()
    {
        var rows = await SeedAsync(3, 1);
        Assert.Equal(4, (await _runner.RunAsync(Opts(apply: true))).Migrated);
        _provider.Assets.Remove(("upload", rows[0].PublicId));                      // retired afterwards
        await _db.PropertyImages.Where(i => i.Id == rows[1].Id).ExecuteUpdateAsync(x => x.SetProperty(i => i.Url, "https://example.invalid/other.jpg"));

        var dry = await _runner.RestoreFromReportAsync(_report, apply: false);
        Assert.Equal(4, dry.Candidates);
        Assert.Equal(0, dry.Migrated);
        Assert.NotEqual(rows[2].OldUrl, await UrlAsync(rows[2]));

        var seen = new List<BackfillItem>();
        var done = await _runner.RestoreFromReportAsync(_report, apply: true, seen.Add);
        Assert.Equal(2, done.Migrated);
        Assert.Equal(1, done.Failed);
        Assert.Equal(1, done.Skipped);
        Assert.Equal(rows[2].OldUrl, await UrlAsync(rows[2]));
        Assert.Equal(rows[3].OldUrl, await UrlAsync(rows[3]));
        Assert.Contains("/image/authenticated/", await UrlAsync(rows[0]));
        Assert.Equal("https://example.invalid/other.jpg", await UrlAsync(rows[1]));
        Assert.Contains(seen, i => i.Outcome == "failed" && i.Detail!.Contains("no longer exists"));
        Assert.True(_provider.Assets.ContainsKey(("authenticated", rows[2].PublicId)), "restore deletes nothing");
        Assert.DoesNotContain(_provider.Calls, c => c.StartsWith("destroy:", StringComparison.Ordinal));
    }

    [DbFact(DisplayName = "FB-13 the batch size and the rate are validated")]
    public async Task Options_AreValidated()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _runner.RunAsync(Opts(false) with { BatchSize = 0 }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _runner.RunAsync(Opts(false) with { MaxPerMinute = 0 }));
    }

    private sealed class Monitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
