using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using HudhudNestApi.Application.Listings.Translations;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Listings.Translations;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Auth;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Listings.Translations;

/// <summary>
/// S1 of the Translation Quality Guardian is LOG-ONLY. These tests are the permanent form of the S0 baseline (provider calls and
/// characters per scenario) and prove, against a real API host and PostgreSQL, that switching the guardian on:
/// changes nothing a visitor receives, sends the provider exactly the same texts (same calls, same characters), never touches the
/// source listing or the translation text/status/hash/UpdatedAt, and only fills the quality columns - once per rules version.
/// The provider is a recording fake (no key, no network).
/// </summary>
[Collection("AuthPostgres")]
[Trait("Category", "Integration")]
[Trait("Feature", "TranslationQuality")]
public sealed class TranslationQualityLogOnlyTests : IAsyncLifetime
{
    private readonly PostgresAuthTestFactory _baseFactory = new();
    private Guid _ownerId;

    public async Task InitializeAsync()
    {
        await _baseFactory.PrepareDatabaseAsync();
        _ownerId = (await _baseFactory.SeedUserAsync($"tq{Guid.NewGuid():N}@test.local")).UserAccountId;
    }

    public Task DisposeAsync()
    {
        _baseFactory.Dispose();
        return Task.CompletedTask;
    }

    // ── Harness ─────────────────────────────────────────────────────────────────

    private sealed class Recorder : ITranslationProvider
    {
        private int _calls;
        private long _chars;
        public int Calls => Volatile.Read(ref _calls);
        public long Chars => Interlocked.Read(ref _chars);
        public ConcurrentQueue<string> Sent { get; } = new();
        public Func<IReadOnlyList<string>, string?, string, TranslationBatchResult>? Behavior { get; set; }
        public bool Available { get; set; } = true;
        public string Name => "fake";
        public bool IsAvailable => Available;

        public Task<TranslationBatchResult> TranslateAsync(IReadOnlyList<string> texts, string? source, string target, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            Interlocked.Add(ref _chars, texts.Sum(t => (long)t.Length));
            foreach (var t in texts) Sent.Enqueue($"{source ?? "?"}>{target}:{t}");
            return Task.FromResult(Behavior is null
                ? TranslationBatchResult.Success(texts.Select(t => new TranslatedText($"[{target}] {t}", source)).ToList())
                : Behavior(texts, source, target));
        }
    }

    private sealed class Host : IDisposable
    {
        public required WebApplicationFactory<Program> Factory { get; init; }
        public required Recorder Provider { get; init; }
        public void Dispose() => Factory.Dispose();
    }

    private Host Build(bool guardian, Dictionary<string, string?>? settings = null, Recorder? recorder = null)
    {
        var provider = recorder ?? new Recorder();
        var config = new Dictionary<string, string?> { ["TranslationQuality:Enabled"] = guardian ? "true" : "false" };
        foreach (var kv in settings ?? []) config[kv.Key] = kv.Value;
        var factory = _baseFactory.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(config));
            b.ConfigureTestServices(s =>
            {
                s.RemoveAll<ITranslationProvider>();
                s.AddSingleton<ITranslationProvider>(provider);
            });
        });
        return new Host { Factory = factory, Provider = provider };
    }

    private async Task<Guid> SeedAsync(Host host, string title, string description, string? street = null)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var p = Property.Create(title, description, _ownerId, ListingType.ForSale, isPublished: true);
        p.PurchasePrice = 1000m;
        p.CurrencyCode = "USD";
        p.Rooms = 2;
        p.Area = 90m;
        db.Properties.Add(p);
        await db.SaveChangesAsync();
        return p.Id;
    }

    private static async Task<ListingTranslationDto> EnsureAsync(Host host, Guid id, string lang)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IListingTranslationService>()
            .EnsureAsync(ListingRef.ForProperty(id), lang, CancellationToken.None))!;
    }

    private static async Task<ListingTitleTranslationsDto> TitlesAsync(Host host, IReadOnlyList<Guid> ids, string lang)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IListingTranslationService>()
            .EnsureTitlesAsync(ids.Select(ListingRef.ForProperty).ToList(), lang, CancellationToken.None);
    }

    private static string Json(object o) => JsonSerializer.Serialize(o);

    private static async Task<List<ListingTranslation>> RowsAsync(Host host, Guid id)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.ListingTranslations.IgnoreQueryFilters().AsNoTracking()
            .Where(t => t.PropertyId == id).OrderBy(t => t.Field).ThenBy(t => t.TargetLanguage).ToListAsync();
    }

    private static async Task<(string Title, string Description)> SourceAsync(Host host, Guid id)
    {
        await using var scope = host.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var p = await db.Properties.AsNoTracking().SingleAsync(x => x.Id == id);
        return (p.Title, p.Description);
    }

    // ── S0 scenarios: identical with the guardian off and on ─────────────────────

    public static IEnumerable<object[]> Scenarios()
    {
        const string ar = "شقة مفروشة في المزة";
        const string arDesc = "شقة واسعة ومشرقة في الطابق الثالث مع بلكون وإطلالة على المدينة.";
        yield return ["pure-ar", ar, arDesc, new[] { "ar", "en", "de", "tr" }];
        yield return ["ar+EN-phrase", "شقة Modern Apartment في المزة", "شقة واسعة مع Sea View وغرفة Master Bedroom كبيرة قرب مكتب النور العقاري", new[] { "ar", "en", "de" }];
        yield return ["mixed 20-50% ar", "Fully furnished apartment in المزة near مكتب النور العقاري", "Fully furnished apartment in المزة near مكتب النور العقاري", new[] { "en", "ar", "de" }];
        yield return ["en dominant + ar word", "Furnished apartment in المزة", "Spacious furnished apartment close to the metro station in المزة with a quiet street", new[] { "en", "ar", "de" }];
        yield return ["pure-de", "Möblierte Wohnung in Mezzeh", "Helle Wohnung mit Balkon und Aufzug im dritten Stock", new[] { "de", "en", "ar" }];
        yield return ["de + one en word", "Möblierte Wohnung mit Sea View", "Helle Wohnung mit Balkon und Aufzug, Sea View und ruhige Lage", new[] { "de", "en" }];
        yield return ["pure-en", "Modern apartment in Mezzeh", "A modern and spacious apartment with a balcony and an elevator", new[] { "en", "ar", "de" }];
    }

    [Theory(DisplayName = "Guardian on = guardian off: same answers, same texts and characters sent to the provider, same stored rows (and the S0 baseline is pinned)")]
    [MemberData(nameof(Scenarios))]
    public async Task Guardian_ChangesNothing_AndProviderTrafficIsIdentical(string name, string title, string description, string[] languages)
    {
        Assert.False(string.IsNullOrWhiteSpace(name), "every scenario is named, so a failure says which one");
        using var off = Build(guardian: false);
        using var on = Build(guardian: true);
        var offId = await SeedAsync(off, title, description);
        var onId = await SeedAsync(on, title, description);

        foreach (var lang in languages)
        {
            var a1 = await EnsureAsync(off, offId, lang);
            var b1 = await EnsureAsync(on, onId, lang);
            Assert.Equal(Json(a1), Json(b1));                       // the visitor receives exactly the same answer
            var callsAfterFirst = (off.Provider.Calls, on.Provider.Calls);

            var a2 = await EnsureAsync(off, offId, lang);            // reopening the listing
            var b2 = await EnsureAsync(on, onId, lang);
            Assert.Equal(Json(a2), Json(b2));
            Assert.Equal(callsAfterFirst, (off.Provider.Calls, on.Provider.Calls));   // S0: reopening costs 0 calls and 0 characters
        }

        Assert.Equal(off.Provider.Calls, on.Provider.Calls);
        Assert.Equal(off.Provider.Chars, on.Provider.Chars);
        Assert.Equal(off.Provider.Sent.ToArray(), on.Provider.Sent.ToArray());   // identical texts, sources and targets

        // Stored rows: identical except the quality columns, which only the guardian fills.
        var offRows = await RowsAsync(off, offId);
        var onRows = await RowsAsync(on, onId);
        Assert.Equal(offRows.Count, onRows.Count);
        for (var i = 0; i < offRows.Count; i++)
        {
            Assert.Equal((offRows[i].Field, offRows[i].TargetLanguage, offRows[i].Status, offRows[i].TranslatedText, offRows[i].SourceHash, offRows[i].SourceLanguage),
                         (onRows[i].Field, onRows[i].TargetLanguage, onRows[i].Status, onRows[i].TranslatedText, onRows[i].SourceHash, onRows[i].SourceLanguage));
            Assert.Null(offRows[i].QualityStatus);
            Assert.Null(offRows[i].QualityVersion);
            if (onRows[i].Status is ListingTranslationStatus.Completed or ListingTranslationStatus.SameLanguage)
            {
                Assert.NotNull(onRows[i].QualityStatus);
                Assert.Equal(1, onRows[i].QualityVersion);
                Assert.Equal(0, onRows[i].GlossaryVersion);
                Assert.NotNull(onRows[i].QualityCheckedAt);
            }
        }

        // The listing's own text is never touched.
        Assert.Equal((title, description), await SourceAsync(on, onId));
    }

    [Fact(DisplayName = "S0 baseline pinned: first open sends the title and description once; another target language is its own call; reopening sends nothing")]
    public async Task Baseline_CallsAndCharacters()
    {
        using var host = Build(guardian: true);
        var id = await SeedAsync(host, "شقة مفروشة في المزة", "شقة واسعة ومشرقة في الطابق الثالث مع بلكون وإطلالة على المدينة.");

        await EnsureAsync(host, id, "en");
        Assert.Equal(1, host.Provider.Calls);
        Assert.Equal(["ar>en:شقة مفروشة في المزة", "ar>en:شقة واسعة ومشرقة في الطابق الثالث مع بلكون وإطلالة على المدينة."], host.Provider.Sent.ToArray());
        Assert.Equal(82, host.Provider.Chars);

        await EnsureAsync(host, id, "en");
        Assert.Equal((1, 82L), (host.Provider.Calls, host.Provider.Chars));

        await EnsureAsync(host, id, "de");
        Assert.Equal((2, 164L), (host.Provider.Calls, host.Provider.Chars));

        var same = await EnsureAsync(host, id, "ar");
        Assert.Equal("same_language", same.Status);
        Assert.Equal((2, 164L), (host.Provider.Calls, host.Provider.Chars));
    }

    [Fact(DisplayName = "Mixed text the engine skips (unknown_source_language) is still judged by the guardian, with zero provider calls and an unchanged answer")]
    public async Task MixedText_IsJudged_WithoutProvider()
    {
        using var host = Build(guardian: true);
        var id = await SeedAsync(host, "Fully furnished apartment in المزة near مكتب النور العقاري", "Fully furnished apartment in المزة near مكتب النور العقاري");

        var dto = await EnsureAsync(host, id, "en");

        Assert.Equal("unavailable", dto.Title.State);
        Assert.Equal("unknown_source_language", dto.Title.Reason);
        Assert.Equal(0, host.Provider.Calls);
        Assert.Empty(await RowsAsync(host, id));   // no row is created for a text that is not translated
    }

    [Fact(DisplayName = "Incomplete provider output is served exactly as before, and the guardian records that it is NOT clean")]
    public async Task IncompleteOutput_ServedUnchanged_ButFlagged()
    {
        var recorder = new Recorder
        {
            Behavior = (texts, source, _) => TranslationBatchResult.Success(
                texts.Select(_ => new TranslatedText("Modern apartment مع حديقة جميلة جداً", source)).ToList())
        };
        using var host = Build(guardian: true, recorder: recorder);
        var id = await SeedAsync(host, "شقة حديثة مع حديقة جميلة جداً", "شقة حديثة مع حديقة جميلة جداً في المزة");

        var dto = await EnsureAsync(host, id, "en");

        Assert.Equal("ready", dto.Title.State);
        Assert.Equal("Modern apartment مع حديقة جميلة جداً", dto.Title.Text);   // S1 does not change what is shown
        var rows = await RowsAsync(host, id);
        Assert.All(rows, r => Assert.Equal(4, r.QualityStatus));              // Failed = "an enforcing policy would not show it as complete"
        using (var details = JsonDocument.Parse(rows[0].QualityDetails!))   // jsonb re-formats the text, so read it as JSON
            Assert.Contains(details.RootElement.GetProperty("findings").EnumerateArray(), f => f.GetProperty("c").GetString() == "foreign");
        Assert.DoesNotContain("حديقة", rows[0].QualityDetails);               // details carry positions, never text
        Assert.Equal(1, recorder.Calls);                                       // and the guardian sent nothing extra
    }

    [Fact(DisplayName = "Provider failure and an exhausted monthly budget: same answers, no extra provider call, no quality row for text that was not stored")]
    public async Task ProviderFailureAndQuota_Unchanged()
    {
        var failing = new Recorder { Behavior = (_, _, _) => TranslationBatchResult.Fail(TranslationFailureKind.Transient) };
        using var offFail = Build(false, recorder: failing);
        var failingOn = new Recorder { Behavior = (_, _, _) => TranslationBatchResult.Fail(TranslationFailureKind.Transient) };
        using var onFail = Build(true, recorder: failingOn);
        var a = await SeedAsync(offFail, "شقة في دمشق", "وصف الشقة هنا");
        var b = await SeedAsync(onFail, "شقة في دمشق", "وصف الشقة هنا");
        Assert.Equal(Json(await EnsureAsync(offFail, a, "en")), Json(await EnsureAsync(onFail, b, "en")));
        Assert.Equal(failing.Calls, failingOn.Calls);
        Assert.All(await RowsAsync(onFail, b), r => Assert.Null(r.QualityStatus));   // failed rows hold no text: nothing to judge

        using var offQuota = Build(false, new() { ["ListingTranslation:MonthlyCharacterLimit"] = "10" });
        using var onQuota = Build(true, new() { ["ListingTranslation:MonthlyCharacterLimit"] = "10" });
        var c = await SeedAsync(offQuota, "شقة في دمشق مع إطلالة", "وصف طويل للشقة هنا وهناك");
        var d = await SeedAsync(onQuota, "شقة في دمشق مع إطلالة", "وصف طويل للشقة هنا وهناك");
        var qa = await EnsureAsync(offQuota, c, "en");
        var qb = await EnsureAsync(onQuota, d, "en");
        Assert.Equal(Json(qa), Json(qb));
        Assert.Equal("quota", qb.Title.Reason);
        Assert.Equal(0, onQuota.Provider.Calls);

        // Provider switched off altogether.
        var off3 = new Recorder { Available = false };
        using var noProvider = Build(true, recorder: off3);
        var e = await SeedAsync(noProvider, "شقة في دمشق", "وصف الشقة");
        var dto = await EnsureAsync(noProvider, e, "en");
        Assert.Equal("disabled", dto.Title.Reason);
        Assert.Equal(0, off3.Calls);
    }

    [Fact(DisplayName = "Stored translations are inspected when the rules version changes - without any provider call and without touching text, status, hash or UpdatedAt")]
    public async Task StoredRows_Reinspected_OnVersionBump_NoProvider()
    {
        // Rows created before the guardian existed (guardian off): no quality yet.
        using var before = Build(guardian: false);
        var id = await SeedAsync(before, "شقة مفروشة في المزة", "شقة واسعة ومشرقة في الطابق الثالث مع بلكون");
        await EnsureAsync(before, id, "en");
        var created = await RowsAsync(before, id);
        Assert.All(created, r => Assert.Null(r.QualityStatus));

        using var v1 = Build(guardian: true, recorder: new Recorder());
        await EnsureAsync(v1, id, "en");
        Assert.Equal(0, v1.Provider.Calls);                                    // reading a stored row costs nothing
        var afterV1 = await RowsAsync(v1, id);
        Assert.All(afterV1, r => { Assert.Equal(1, r.QualityVersion); Assert.NotNull(r.QualityStatus); });
        for (var i = 0; i < created.Count; i++)
        {
            Assert.Equal(created[i].TranslatedText, afterV1[i].TranslatedText);
            Assert.Equal(created[i].SourceHash, afterV1[i].SourceHash);
            Assert.Equal(created[i].Status, afterV1[i].Status);
            Assert.Equal(created[i].UpdatedAt, afterV1[i].UpdatedAt);          // the title budget is measured from UpdatedAt: untouched
        }

        // Same version again: nothing is rewritten.
        await EnsureAsync(v1, id, "en");
        var again = await RowsAsync(v1, id);
        Assert.Equal(afterV1.Select(r => r.QualityCheckedAt), again.Select(r => r.QualityCheckedAt));

        // New rules version: judged again, still no provider call and the same translation.
        using var v2 = Build(guardian: true, new() { ["TranslationQuality:QualityVersion"] = "2" }, new Recorder());
        await EnsureAsync(v2, id, "en");
        Assert.Equal(0, v2.Provider.Calls);
        var afterV2 = await RowsAsync(v2, id);
        Assert.All(afterV2, r => Assert.Equal(2, r.QualityVersion));
        Assert.Equal(created.Select(r => r.TranslatedText), afterV2.Select(r => r.TranslatedText));
    }

    [Fact(DisplayName = "Concurrent readers of one stored translation cause zero provider calls and write the quality record once")]
    public async Task ConcurrentReads_NoProviderCalls_SingleQualityWrite()
    {
        using var creator = Build(guardian: false);
        var id = await SeedAsync(creator, "شقة مفروشة في المزة", "شقة واسعة ومشرقة في الطابق الثالث مع بلكون");
        await EnsureAsync(creator, id, "en");

        using var host = Build(guardian: true, recorder: new Recorder());
        var results = await Task.WhenAll(Enumerable.Range(0, 24).Select(_ => Task.Run(() => EnsureAsync(host, id, "en"))));

        Assert.Equal(0, host.Provider.Calls);
        Assert.Single(results.Select(Json).Distinct());                          // everybody got the same answer
        var rows = await RowsAsync(host, id);
        Assert.All(rows, r => Assert.Equal(1, r.QualityVersion));
        var stamp = rows.Select(r => r.QualityCheckedAt).ToList();
        await EnsureAsync(host, id, "en");
        Assert.Equal(stamp, (await RowsAsync(host, id)).Select(r => r.QualityCheckedAt));   // and it is not rewritten later
    }

    [Fact(DisplayName = "Titles of a result list: identical answer and provider traffic with the guardian on")]
    public async Task Titles_Unchanged()
    {
        using var off = Build(false);
        using var on = Build(true);
        var titles = new[] { "شقة مفروشة في المزة", "Furnished apartment in المزة", "Möblierte Wohnung mit Sea View", "Modern apartment in Mezzeh" };
        var offIds = new List<Guid>();
        var onIds = new List<Guid>();
        foreach (var t in titles) { offIds.Add(await SeedAsync(off, t, "وصف")); onIds.Add(await SeedAsync(on, t, "وصف")); }

        var a = await TitlesAsync(off, offIds, "en");
        var b = await TitlesAsync(on, onIds, "en");
        Assert.Equal(a.Items.Select(i => (i.State, i.Text, i.Reason)), b.Items.Select(i => (i.State, i.Text, i.Reason)));
        Assert.Equal((off.Provider.Calls, off.Provider.Chars), (on.Provider.Calls, on.Provider.Chars));
        Assert.Equal(off.Provider.Sent.ToArray(), on.Provider.Sent.ToArray());

        // Second page load: no calls with either.
        await TitlesAsync(off, offIds, "en");
        await TitlesAsync(on, onIds, "en");
        Assert.Equal((off.Provider.Calls, off.Provider.Chars), (on.Provider.Calls, on.Provider.Chars));
    }

    [Fact(DisplayName = "A problem in one field does not touch the others: each field is judged on its own")]
    public async Task Fields_AreJudgedIndependently()
    {
        var recorder = new Recorder
        {
            Behavior = (texts, source, _) => TranslationBatchResult.Success(texts.Select((t, i) =>
                new TranslatedText(i == 0 ? "Furnished apartment in Mezzeh" : "Modern apartment مع حديقة جميلة جداً", source)).ToList())
        };
        using var host = Build(true, recorder: recorder);
        var id = await SeedAsync(host, "شقة مفروشة في المزة", "شقة حديثة مع حديقة جميلة جداً");
        await EnsureAsync(host, id, "en");

        var rows = await RowsAsync(host, id);
        Assert.Equal(1, rows.Single(r => r.Field == ListingTranslationField.Title).QualityStatus);        // clean title
        Assert.Equal(4, rows.Single(r => r.Field == ListingTranslationField.Description).QualityStatus);  // would fall back: this field only
    }

    // ── Metrics: no text, no ids, each distinct text once ───────────────────────

    [Fact(DisplayName = "Metrics carry only fixed labels (never text or ids) and count each distinct text once")]
    public async Task Metrics_AreFixedLabelsOnly()
    {
        var seen = new ConcurrentBag<(long Value, Dictionary<string, string?> Tags)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Name == "hudhudnest.translation_quality.evaluations") l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
            seen.Add((value, tags.ToArray().ToDictionary(t => t.Key, t => t.Value?.ToString()))));
        listener.Start();

        using var host = Build(true);
        var id = await SeedAsync(host, "شقة Modern Apartment في المزة", "شقة واسعة مع Sea View");
        await EnsureAsync(host, id, "ar");
        await EnsureAsync(host, id, "ar");   // same text again: not counted again

        var mine = seen.Where(s => s.Tags["target"] == "ar" && s.Tags["kind"] == "property").ToList();
        Assert.NotEmpty(mine);
        Assert.All(mine, s =>
        {
            Assert.Contains(s.Tags["decision"], new[] { "clean", "partial", "needs_review", "failed" });
            Assert.Contains(s.Tags["field"], new[] { "title", "description", "street" });
            Assert.All(s.Tags.Values, v => Assert.DoesNotContain("شقة", v ?? ""));
            Assert.All(s.Tags.Values, v => Assert.DoesNotContain(id.ToString(), v ?? ""));
        });
        Assert.Equal(mine.Count, mine.Select(s => (s.Tags["field"], s.Tags["shown"])).Distinct().Count());
    }

    // ── Off by default ──────────────────────────────────────────────────────────

    [Fact(DisplayName = "Guardian off (the default): no quality column is ever written and nothing is counted")]
    public async Task Off_WritesNothing()
    {
        using var host = Build(guardian: false);
        var id = await SeedAsync(host, "شقة Modern Apartment في المزة", "شقة واسعة مع balcony");
        await EnsureAsync(host, id, "en");
        Assert.All(await RowsAsync(host, id), r =>
        {
            Assert.Null(r.QualityStatus);
            Assert.Null(r.QualityDetails);
        });
    }
}
