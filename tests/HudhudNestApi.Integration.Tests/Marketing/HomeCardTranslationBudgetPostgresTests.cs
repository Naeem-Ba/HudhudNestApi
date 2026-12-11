using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Listings.Translations;
using HudhudNestApi.Application.Marketing.HomeCards;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Auth;
using Xunit;

namespace HudhudNestApi.Integration.Tests.Marketing.HomeCards;

/// <summary>
/// Home-card automatic translation is paid from the SAME monthly character budget as listing translation, through the SAME
/// atomic store method (<see cref="IListingTranslationStore.TryReserveBudgetAsync"/>), against a real PostgreSQL.
/// The provider is a recording fake: these tests prove OUR accounting, not any vendor. Months used here are in year 2098
/// so they can never collide with the current month's real usage row.
/// </summary>
[Collection("AuthPostgres")]
[Trait("Category", "Integration")]
[Trait("Feature", "HomeCardTranslationBudget")]
public sealed class HomeCardTranslationBudgetPostgresTests : IAsyncLifetime
{
    private readonly PostgresAuthTestFactory _factory = new();

    public async Task InitializeAsync() => await _factory.PrepareDatabaseAsync();

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private sealed class RecordingProvider : ITranslationProvider
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public ConcurrentQueue<IReadOnlyList<string>> Sent { get; } = new();
        public bool Fail { get; set; }
        public bool Throw { get; set; }
        public string Name => "fake";
        public bool IsAvailable => true;

        public Task<TranslationBatchResult> TranslateAsync(IReadOnlyList<string> texts, string? sourceLanguage, string targetLanguage, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            Sent.Enqueue(texts);
            if (Throw) throw new HttpRequestException("boom");
            return Task.FromResult(Fail
                ? TranslationBatchResult.Fail(TranslationFailureKind.Transient)
                : TranslationBatchResult.Success(texts.Select(t => new TranslatedText($"[{targetLanguage}] {t}", "AR")).ToList()));
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static HomeCardTranslationDto Ar(string title, string description, string? cta = null) => new("ar", title, description, cta);
    private static HomeCardTranslationDto Auto(string language) => new(language, "", "", null, true);

    private async Task<IReadOnlyList<HomeCard>> RunAsync(RecordingProvider provider, DateTimeOffset now, long limit, params HomeCardTranslationDto[] requested)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var translator = new HomeCardAutoTranslator(
            provider, NullLogger<HomeCardAutoTranslator>.Instance,
            scope.ServiceProvider.GetRequiredService<IListingTranslationStore>(),
            new StaticOptions(new ListingTranslationOptions { MonthlyCharacterLimit = limit }), new FixedClock(now));
        return (await translator.BuildAsync(requested, [], default)).Select(t => new HomeCard(t)).ToList();
    }

    private sealed record HomeCard(Domain.Marketing.Entities.HomeCardTranslation Translation);

    private sealed class StaticOptions(ListingTranslationOptions value) : IOptionsMonitor<ListingTranslationOptions>
    {
        public ListingTranslationOptions CurrentValue => value;
        public ListingTranslationOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<ListingTranslationOptions, string?> listener) => null;
    }

    private async Task<long> UsedAsync(string month)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.TranslationMonthlyUsages.Where(u => u.Month == month).Select(u => u.Characters).SingleOrDefaultAsync();
    }

    private static async Task<string[]> CodesAsync(Func<Task> act)
    {
        var ex = await Assert.ThrowsAsync<ValidationException>(act);
        return ex.ErrorCodes.SelectMany(e => e.Value).ToArray();
    }

    [Fact(DisplayName = "Characters booked == characters actually sent to the provider (the engine's rule: length of each sent text)")]
    public async Task BookedCharactersEqualCharactersSent()
    {
        var provider = new RecordingProvider();
        var now = new DateTimeOffset(2098, 3, 10, 12, 0, 0, TimeSpan.Zero);

        // Surrounding spaces are trimmed before sending; what counts is what is sent. One Arabic title/description/CTA, two languages.
        await RunAsync(provider, now, 400_000, Ar("  عرض الشتاء ", " خصم خاص على كل العقارات ", " اكتشف "), Auto("en"), Auto("de"));

        var sent = provider.Sent.Sum(texts => texts.Sum(t => (long)t.Length));
        Assert.Equal(2, provider.Calls);
        Assert.Equal(2 * ("عرض الشتاء".Length + "خصم خاص على كل العقارات".Length + "اكتشف".Length), sent);
        Assert.Equal(sent, await UsedAsync("2098-03"));
    }

    [Fact(DisplayName = "One reservation per real provider call: a kept (unchanged-source) translation books nothing")]
    public async Task OneReservationPerCall()
    {
        var provider = new RecordingProvider();
        var now = new DateTimeOffset(2098, 4, 10, 12, 0, 0, TimeSpan.Zero);
        await using var scope = _factory.Services.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IListingTranslationStore>();
        var translator = new HomeCardAutoTranslator(provider, NullLogger<HomeCardAutoTranslator>.Instance, store,
            new StaticOptions(new ListingTranslationOptions()), new FixedClock(now));
        var request = new[] { Ar("عنوان", "وصف"), Auto("en") };

        var first = await translator.BuildAsync(request, [], default);
        var booked = await UsedAsync("2098-04");
        var again = await translator.BuildAsync(request, first.Where(t => t.Language == "en").ToList(), default);

        Assert.Equal(1, provider.Calls);
        Assert.Equal("عنوان".Length + "وصف".Length, booked);
        Assert.Equal(booked, await UsedAsync("2098-04"));
        Assert.Equal(first.Single(t => t.Language == "en").SourceHash, again.Single(t => t.Language == "en").SourceHash);
    }

    [Fact(DisplayName = "Concurrent saves can never push the month past the limit, and every provider call was paid for first")]
    public async Task ConcurrentCallsCannotExceedTheLimit()
    {
        var provider = new RecordingProvider();
        var now = new DateTimeOffset(2098, 5, 10, 12, 0, 0, TimeSpan.Zero);
        var perCall = "عنوان".Length + "وصف".Length;           // 8 characters per language
        var limit = perCall * 10L;                              // room for exactly 10 calls

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 40).Select(async _ =>
        {
            try { await RunAsync(provider, now, limit, Ar("عنوان", "وصف"), Auto("en")); return (string?)null; }
            catch (ValidationException ex) { return ex.ErrorCodes.SelectMany(e => e.Value).Single(); }
        }));

        Assert.Equal(10, outcomes.Count(o => o is null));
        Assert.All(outcomes.Where(o => o is not null), o => Assert.Equal("TRANSLATION_QUOTA:en", o));
        Assert.Equal(10, provider.Calls);
        Assert.Equal(limit, await UsedAsync("2098-05"));
    }

    [Fact(DisplayName = "The accounting month is the UTC month, exactly like the listing engine; a new month starts from zero")]
    public async Task MonthBoundaryIsUtc()
    {
        var provider = new RecordingProvider();
        var perCall = "عنوان".Length + "وصف".Length;
        var limit = perCall * 1L;                               // room for one call per month

        // 21:30 UTC on the 30th is already the 1st in Damascus (UTC+3): it still belongs to the UTC month.
        await RunAsync(provider, new DateTimeOffset(2098, 6, 30, 21, 30, 0, TimeSpan.Zero), limit, Ar("عنوان", "وصف"), Auto("en"));
        Assert.Equal(perCall, await UsedAsync("2098-06"));
        Assert.Equal(0, await UsedAsync("2098-07"));

        // The month is full: the next call in the same month is refused...
        var refused = await CodesAsync(() => RunAsync(provider, new DateTimeOffset(2098, 6, 30, 23, 59, 59, TimeSpan.Zero), limit, Ar("عنوان", "وصف"), Auto("en")));
        Assert.Equal(["TRANSLATION_QUOTA:en"], refused);
        Assert.Equal(1, provider.Calls);

        // ...and the very next second belongs to a new month with a fresh budget.
        await RunAsync(provider, new DateTimeOffset(2098, 7, 1, 0, 0, 0, TimeSpan.Zero), limit, Ar("عنوان", "وصف"), Auto("en"));
        Assert.Equal(2, provider.Calls);
        Assert.Equal(perCall, await UsedAsync("2098-07"));
        Assert.Equal(perCall, await UsedAsync("2098-06"));
    }

    [Fact(DisplayName = "A single request larger than the whole limit is refused without touching the usage row")]
    public async Task RequestLargerThanLimit_IsRefusedAndBooksNothing()
    {
        var provider = new RecordingProvider();
        var now = new DateTimeOffset(2098, 8, 10, 12, 0, 0, TimeSpan.Zero);

        var codes = await CodesAsync(() => RunAsync(provider, now, 5, Ar("عنوان", "وصف"), Auto("en")));

        Assert.Equal(["TRANSLATION_QUOTA:en"], codes);
        Assert.Equal(0, provider.Calls);
        Assert.Equal(0, await UsedAsync("2098-08"));
    }

    [Theory(DisplayName = "Provider failure AFTER a successful reservation: reported as TRANSLATION_FAILED, nothing saved, characters stay booked (same as the listing engine)")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProviderFailureAfterReservation_KeepsCharactersBooked(bool throws)
    {
        var provider = new RecordingProvider { Fail = !throws, Throw = throws };
        var now = new DateTimeOffset(2098, throws ? 9 : 10, 10, 12, 0, 0, TimeSpan.Zero);
        var month = throws ? "2098-09" : "2098-10";

        var codes = await CodesAsync(() => RunAsync(provider, now, 400_000, Ar("عنوان", "وصف"), Auto("en")));

        Assert.Equal(["TRANSLATION_FAILED:en"], codes);
        Assert.Equal(1, provider.Calls);
        Assert.Equal("عنوان".Length + "وصف".Length, await UsedAsync(month));
    }

    [Fact(DisplayName = "Manual translations and an Arabic-only card never touch the budget or the provider")]
    public async Task ManualAndArabicOnly_BookNothing()
    {
        var provider = new RecordingProvider();
        var now = new DateTimeOffset(2098, 11, 10, 12, 0, 0, TimeSpan.Zero);

        var saved = await RunAsync(provider, now, 400_000, Ar("عنوان", "وصف"), new HomeCardTranslationDto("en", "Title", "Text", null));

        Assert.Equal(2, saved.Count);
        Assert.Equal(0, provider.Calls);
        Assert.Equal(0, await UsedAsync("2098-11"));
    }

    [Fact(DisplayName = "The stored source hash algorithm is unchanged (pinned)")]
    public void SourceHashIsPinned()
    {
        // SHA-256 of "عنوان\nوصف\n" (title, description, empty CTA), lowercase hex. Computed from the code on master before this change.
        Assert.Equal(PinnedHash, HomeCardAutoTranslator.SourceHashOf("عنوان", "وصف", null));
    }

    private const string PinnedHash = "05625ddec9b3e93763cd5a5841f010706bb95c078b88f7734b32a24cd9c95ccf";
}
