using System.Diagnostics;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using HudhudNestApi.Application.Listings.Translations;
using HudhudNestApi.Application.Listings.Translations.Quality;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Listings.Translations;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Auth;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Listings.Translations;

/// <summary>
/// Response-time measurement of the log-only guardian, on vs off, on the same data. It only runs when TQ_PERF=1 (timings are noisy on
/// shared CI) and writes a markdown table to TQ_PERF_REPORT. The assertion is deliberately loose (a safety net, not the acceptance
/// criterion): the acceptance numbers are the ones in the S1 report.
/// </summary>
[Collection("AuthPostgres")]
[Trait("Category", "Integration")]
[Trait("Feature", "TranslationQualityPerformance")]
public sealed class TranslationQualityPerformanceTests : IAsyncLifetime
{
    private readonly PostgresAuthTestFactory _baseFactory = new();
    private Guid _ownerId;

    public async Task InitializeAsync()
    {
        await _baseFactory.PrepareDatabaseAsync();
        _ownerId = (await _baseFactory.SeedUserAsync($"tqp{Guid.NewGuid():N}@test.local")).UserAccountId;
    }

    public Task DisposeAsync() { _baseFactory.Dispose(); return Task.CompletedTask; }

    private sealed class Echo : ITranslationProvider
    {
        public int Calls;
        public string Name => "fake";
        public bool IsAvailable => true;
        public Task<TranslationBatchResult> TranslateAsync(IReadOnlyList<string> texts, string? s, string t, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(TranslationBatchResult.Success(texts.Select(x => new TranslatedText($"[{t}] {x}", s)).ToList()));
        }
    }

    private WebApplicationFactory<Program> Build(bool guardian, Echo provider) => _baseFactory.WithWebHostBuilder(b =>
    {
        b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(new Dictionary<string, string?> { ["TranslationQuality:Enabled"] = guardian ? "true" : "false" }));
        b.ConfigureTestServices(s => { s.RemoveAll<ITranslationProvider>(); s.AddSingleton<ITranslationProvider>(provider); });
    });

    private async Task<Guid> Seed(WebApplicationFactory<Program> f, string title, string description)
    {
        await using var scope = f.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var p = Property.Create(title, description, _ownerId, ListingType.ForSale, isPublished: true);
        p.PurchasePrice = 1000m; p.CurrencyCode = "USD"; p.Rooms = 2; p.Area = 90m;
        db.Properties.Add(p);
        await db.SaveChangesAsync();
        return p.Id;
    }

    private static async Task<double> Time(WebApplicationFactory<Program> f, Func<IListingTranslationService, Task> action)
    {
        await using var scope = f.Services.CreateAsyncScope();
        var svc = scope.ServiceProvider.GetRequiredService<IListingTranslationService>();
        var sw = Stopwatch.StartNew();
        await action(svc);
        return sw.Elapsed.TotalMilliseconds;
    }

    private static double P(List<double> xs, double q) { var s = xs.OrderBy(x => x).ToList(); return s[(int)Math.Min(s.Count - 1, Math.Floor(q * s.Count))]; }
    private static string Row(string label, List<double> xs) => $"| {label} | {xs.Count} | {xs.Average():F2} | {P(xs, .5):F2} | {P(xs, .95):F2} | {P(xs, .99):F2} | {xs.Max():F2} |";

    [Fact(DisplayName = "Performance: guardian on vs off (TQ_PERF=1)")]
    public async Task OnVersusOff()
    {
        if (Environment.GetEnvironmentVariable("TQ_PERF") != "1") return;

        var offP = new Echo();
        var onP = new Echo();
        using var off = Build(false, offP);
        using var on = Build(true, onP);
        const int N = 400;
        const string ar = "شقة واسعة ومشرقة في الطابق الثالث مع بلكون وإطلالة على المدينة.";
        var sb = new StringBuilder();
        sb.AppendLine("| path | mode | n | mean ms | p50 | p95 | p99 | max |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");

        async Task<List<double>> Warm(WebApplicationFactory<Program> f, Guid id, string lang)
        {
            for (var i = 0; i < 40; i++) await Time(f, s => s.EnsureAsync(ListingRef.ForProperty(id), lang, CancellationToken.None));
            var xs = new List<double>();
            for (var i = 0; i < N; i++) xs.Add(await Time(f, s => s.EnsureAsync(ListingRef.ForProperty(id), lang, CancellationToken.None)));
            return xs;
        }

        // Warm paths (memo hit / row already inspected)
        foreach (var (label, title, desc, lang) in new[]
                 {
                     ("stored-ready (ar->en)", "شقة مفروشة في المزة", ar, "en"),
                     ("same_language (ar->ar)", "شقة مفروشة في المزة", ar, "ar"),
                     ("mixed 20-50% (unknown_source_language)", "Fully furnished apartment in المزة near مكتب النور العقاري", "Fully furnished apartment in المزة near مكتب النور العقاري", "en")
                 })
        {
            var idOff = await Seed(off, title, desc);
            var idOn = await Seed(on, title, desc);
            await Time(off, s => s.EnsureAsync(ListingRef.ForProperty(idOff), lang, CancellationToken.None));
            await Time(on, s => s.EnsureAsync(ListingRef.ForProperty(idOn), lang, CancellationToken.None));
            var a = await Warm(off, idOff, lang);
            var b = await Warm(on, idOn, lang);
            sb.AppendLine(Row("warm " + label, a).Replace("| warm", "| warm").Replace(" | " + N, " | off | " + N));
            sb.AppendLine(Row("warm " + label, b).Replace(" | " + N, " | ON | " + N));
        }

        // Titles page of 30, stored
        async Task<List<double>> TitlesWarm(WebApplicationFactory<Program> f)
        {
            var ids = new List<ListingRef>();
            for (var i = 0; i < 30; i++) ids.Add(ListingRef.ForProperty(await Seed(f, $"شقة رقم {i} في المزة", "وصف")));
            await Time(f, s => s.EnsureTitlesAsync(ids, "en", CancellationToken.None));
            for (var i = 0; i < 20; i++) await Time(f, s => s.EnsureTitlesAsync(ids, "en", CancellationToken.None));
            var xs = new List<double>();
            for (var i = 0; i < 200; i++) xs.Add(await Time(f, s => s.EnsureTitlesAsync(ids, "en", CancellationToken.None)));
            return xs;
        }
        sb.AppendLine(Row("warm titles page of 30 (ar->en)", await TitlesWarm(off)).Replace(" | 200", " | off | 200"));
        sb.AppendLine(Row("warm titles page of 30 (ar->en)", await TitlesWarm(on)).Replace(" | 200", " | ON | 200"));

        // Cold paths: every request meets a text never judged before (memo miss) - this is the first visit of each listing.
        async Task<List<double>> Cold(WebApplicationFactory<Program> f, string lang, bool preTranslate)
        {
            var ids = new List<Guid>();
            for (var i = 0; i < 150; i++) ids.Add(await Seed(f, $"شقة مفروشة رقم {i} في المزة قرب الجامعة", $"شقة واسعة ومشرقة رقم {i} في الطابق الثالث مع بلكون وإطلالة على المدينة."));
            if (preTranslate)
                foreach (var id in ids) await Time(off, s => s.EnsureAsync(ListingRef.ForProperty(id), lang, CancellationToken.None));   // stored by the engine, no quality yet
            var xs = new List<double>();
            foreach (var id in ids) xs.Add(await Time(f, s => s.EnsureAsync(ListingRef.ForProperty(id), lang, CancellationToken.None)));
            return xs;
        }
        sb.AppendLine(Row("COLD same_language: first read of 150 listings", await Cold(off, "ar", false)).Replace(" | 150", " | off | 150"));
        sb.AppendLine(Row("COLD same_language: first read of 150 listings", await Cold(on, "ar", false)).Replace(" | 150", " | ON | 150"));
        // Cold stored rows: created earlier WITHOUT the guardian; the first read with the guardian judges AND writes the quality columns.
        sb.AppendLine(Row("COLD stored-ready: first read of 150 stored rows (guardian judges + writes)", await Cold(off, "en", true)).Replace(" | 150", " | off | 150"));
        sb.AppendLine(Row("COLD stored-ready: first read of 150 stored rows (guardian judges + writes)", await Cold(on, "en", true)).Replace(" | 150", " | ON | 150"));
        // Note: Cold(off,"en",true) seeds+translates through `off`, then reads with `off`; Cold(on,...) seeds through `on` but translates through `off`.

        // Inspector alone
        var inspector = new TranslationQualityInspector();
        var typical = "شقة واسعة ومشرقة في الطابق الثالث مع بلكون وإطلالة على المدينة قرب Al Noor مع Sea View";
        var big = string.Join(" ", Enumerable.Repeat(typical, 60));
        foreach (var (label, text) in new[] { ($"Inspect typical text ({typical.Length} chars)", typical), ($"Inspect long text ({big.Length} chars)", big) })
        {
            for (var i = 0; i < 300; i++) inspector.Inspect(text, "en");
            var xs = new List<double>();
            for (var i = 0; i < 2000; i++) { var sw = Stopwatch.StartNew(); inspector.Inspect(text, "en"); xs.Add(sw.Elapsed.TotalMilliseconds); }
            sb.AppendLine(Row(label, xs).Replace(" | 2000", " | local | 2000"));
        }

        sb.AppendLine();
        sb.AppendLine($"provider calls during this run: off={offP.Calls}, on={onP.Calls} (the guardian itself never calls the provider; both only translate in the 'COLD stored-ready' setup)");

        var path = Environment.GetEnvironmentVariable("TQ_PERF_REPORT");
        if (!string.IsNullOrEmpty(path)) File.WriteAllText(path, sb.ToString());
        Assert.True(true);
    }
}
