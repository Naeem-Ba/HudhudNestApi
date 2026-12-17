using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using HudhudNestApi.Application.Listings.Translations;
using HudhudNestApi.Application.Marketing.HomeCards;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Search.Entities;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Marketing;

/// <summary>Never caches: every request in these tests must see the data of that moment.</summary>
internal sealed class PassThroughHomeCardsCache : IHomeCardsCache
{
    public Task<T> GetOrCreateAsync<T>(string key, TimeSpan ttl, Func<CancellationToken, Task<T>> factory, CancellationToken ct = default)
        => factory(ct);
}

/// <summary>A translation provider that needs no network: "[lang] text", counts its calls, and can pretend to be unconfigured.</summary>
internal sealed class FakeTranslationProvider : ITranslationProvider
{
    public int Calls;
    public bool Available = true;
    public string Name => "fake";
    public bool IsAvailable => Available;

    public Task<TranslationBatchResult> TranslateAsync(IReadOnlyList<string> texts, string? sourceLanguage, string targetLanguage, CancellationToken ct)
    {
        Interlocked.Increment(ref Calls);
        return Task.FromResult(TranslationBatchResult.Success(texts.Select(t => new TranslatedText($"[{targetLanguage}] {t}", sourceLanguage)).ToList()));
    }
}

/// <summary>
/// The smart home carousel against a real host and a real PostgreSQL + PostGIS database: nearest-first ordering by the GiST
/// index, listings that must never appear, the privacy of saved searches, the admin lifecycle behind the Admin role, and
/// the impression/click counters (including a concurrent burst against the unique dedupe index).
/// </summary>
public sealed class HomeCardsApiTests : IAsyncLifetime
{
    // Central Damascus.
    private const double Lat = 33.5138, Lng = 36.2765;

    private readonly FakeTranslationProvider _translator = new();
    private readonly InvestmentApiTestFactory _factory;

    public HomeCardsApiTests()
    {
        _factory = new InvestmentApiTestFactory(services =>
        {
            services.RemoveAll<IHomeCardsCache>();
            services.AddScoped<IHomeCardsCache, PassThroughHomeCardsCache>();
            services.RemoveAll<ITranslationProvider>();
            services.AddSingleton<ITranslationProvider>(_translator);
        });
    }

    private SeededUser _admin = null!;
    private SeededUser _member = null!;
    private int _govA, _govB;

    private HttpClient Anonymous => _factory.CreateClient();
    private HttpClient Admin => _factory.AuthedClient(_admin.AccessToken);

    public async Task InitializeAsync()
    {
        await _factory.PrepareDatabaseAsync();
        await _factory.InScopeAsync(services => HudhudNestApi.Infrastructure.Persistence.Seeds.DatabaseSeeder.SeedAsync(services));
        _admin = await _factory.SeedUserAsync("homecards-admin", RoleNames.Admin);
        _member = await _factory.SeedUserAsync("homecards-member");
        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var govs = await db.Governorates.AsNoTracking().OrderBy(g => g.Id).Select(g => g.Id).Take(2).ToListAsync();
            _govA = govs[0];
            _govB = govs[1];
        });
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    // ── helpers ────────────────────────────────────────────────────────────────────

    private Task<Guid> Listing(string title, double lat, double lng, int gov, Action<Property>? tweak = null, ListingType type = ListingType.ForSale)
        => _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var p = Property.Create(title, "desc", _member.Id, type, currencyCode: "USD");
            p.Latitude = (decimal)lat;
            p.Longitude = (decimal)lng;
            p.GovernorateId = gov;
            if (type != ListingType.ForRent) p.PurchasePrice = 100_000;
            if (type != ListingType.ForSale) p.ColdRent = 400;
            tweak?.Invoke(p);
            db.Properties.Add(p);
            await db.SaveChangesAsync();
            return p.Id;
        });

    private static object CardBody(
        string? link = "/search", string audience = "Everyone", int[]? governorates = null, DateTime? start = null, DateTime? end = null,
        string[]? intents = null, bool cta = true, object[]? translations = null, int priority = 50, string badge = "Offer")
        => new
        {
            priority,
            startsAtUtc = start,
            endsAtUtc = end,
            timeZoneId = "Asia/Damascus",
            accountAudience = audience,
            intents,
            targetGovernorateIds = governorates,
            badge,
            linkUrl = link,
            showCta = cta,
            translations = translations ?? new object[]
            {
                new { language = "ar", title = "عرض خاص", description = "وصف الحملة", ctaLabel = "اكتشف" },
                new { language = "en", title = "Special offer", description = "Campaign text", ctaLabel = "Explore" }
            }
        };

    private async Task<JsonElement> CreateCardAsync(object body, bool publish = true)
    {
        var created = await Admin.PostAsJsonAsync("/api/admin/home-cards", body);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var card = await created.Content.ReadFromJsonAsync<JsonElement>();
        if (!publish) return card;
        var published = await Admin.PostAsync($"/api/admin/home-cards/{card.GetProperty("id").GetGuid()}/publish", null);
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        return await published.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<JsonElement> GetCardsAsync(string query, HttpClient? client = null)
    {
        var response = await (client ?? Anonymous).GetAsync("/api/home-cards" + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static List<JsonElement> Slides(JsonElement root) => root.GetProperty("slides").EnumerateArray().ToList();
    private static string[] Titles(JsonElement root)
        => Slides(root).Select(s => s.GetProperty("property").ValueKind == JsonValueKind.Object
            ? s.GetProperty("property").GetProperty("title").GetString()!
            : "promo:" + s.GetProperty("promo").GetProperty("title").GetString()).ToArray();

    // ── listings: PostGIS ordering and exclusions ──────────────────────────────────

    [Fact]
    public async Task Listings_come_nearest_first_and_unfit_ones_never_appear()
    {
        await Listing("far-9km", 33.60, 36.2765, _govA);
        await Listing("near-300m", 33.5165, 36.2765, _govA);
        await Listing("mid-3km", 33.54, 36.2765, _govA);
        await Listing("other-governorate-300km", 36.20, 37.16, _govB);
        await Listing("expired", 33.5140, 36.2765, _govA, p => p.ExpiresAt = DateTime.UtcNow.AddDays(-1));
        await Listing("archived", 33.5141, 36.2765, _govA, p => p.ChangeStatus(PropertyStatus.Archived));
        await Listing("sold", 33.5142, 36.2765, _govA, p => p.ChangeStatus(PropertyStatus.Sold));
        await Listing("unpublished", 33.5143, 36.2765, _govA, p => p.Unpublish());
        await Listing("taken-down", 33.5144, 36.2765, _govA, p => p.TakeDown(_admin.Id, "policy"));
        await Listing("for-rent-only", 33.5145, 36.2765, _govA, null, ListingType.ForRent);

        var result = await GetCardsAsync($"?latitude={Lat}&longitude={Lng}&listingType={(int)ListingType.ForSale}");

        Assert.Equal(["near-300m", "mid-3km", "far-9km"], Titles(result));
        var tiers = Slides(result).Select(s => s.GetProperty("property").GetProperty("tier").GetString()!).ToArray();
        Assert.Equal(["nearby", "nearby", "nearby"], tiers);
    }

    [Fact]
    public async Task A_reserved_listing_is_shown_and_a_featured_one_is_labelled_only_while_the_window_is_open()
    {
        await Listing("reserved", 33.5150, 36.2765, _govA, p => p.ChangeStatus(PropertyStatus.Reserved));
        await Listing("featured-now", 33.5160, 36.2765, _govA, p => p.MarkFeatured(TimeSpan.FromDays(3), DateTime.UtcNow));
        await Listing("featured-lapsed", 33.5155, 36.2765, _govA, p => p.MarkFeatured(TimeSpan.FromMinutes(1), DateTime.UtcNow.AddDays(-2)));

        var result = await GetCardsAsync($"?latitude={Lat}&longitude={Lng}&listingType={(int)ListingType.ForSale}");
        var byTitle = Slides(result).ToDictionary(s => s.GetProperty("property").GetProperty("title").GetString()!, s => s.GetProperty("property"));

        Assert.True(byTitle["featured-now"].GetProperty("isFeatured").GetBoolean());
        Assert.False(byTitle["featured-lapsed"].GetProperty("isFeatured").GetBoolean());
        Assert.True(byTitle.ContainsKey("reserved"));
        // A featured listing that passed the same gates comes first even though it is farther than the others.
        Assert.Equal("featured-now", Titles(result)[0]);
    }

    [Fact]
    public async Task The_answer_leaks_no_coordinates_no_owner_and_is_never_cached_by_the_browser()
    {
        await Listing("private-check", 33.5150, 36.2765, _govA);
        var response = await Anonymous.GetAsync($"/api/home-cards?latitude={Lat}&longitude={Lng}");
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.DoesNotContain("latitude", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("longitude", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("owner", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_member.Id.ToString(), json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(_member.Email, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("33.5", json);
    }

    [Fact]
    public async Task Garbage_parameters_never_break_the_page()
    {
        await Listing("something", 33.5150, 36.2765, _govA);
        foreach (var query in new[]
                 {
                     "?latitude=999&longitude=abc", "?listingType=77&propertyTypeId=-1", "?minPrice=-5&maxPrice=NaN", "?governorateId=999999999",
                     "?language=zz", "?latitude=NaN&longitude=NaN", "?minRooms=99999999999", "?intent=<script>"
                 })
        {
            var response = await Anonymous.GetAsync("/api/home-cards" + query);
            Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity,
                $"{query} -> {(int)response.StatusCode}");
            Assert.NotEqual(HttpStatusCode.InternalServerError, response.StatusCode);
        }
    }

    [Fact]
    public async Task With_no_interest_at_all_the_newest_listings_are_returned_and_an_empty_site_gives_an_empty_list()
    {
        var empty = await GetCardsAsync(string.Empty);
        Assert.Empty(Slides(empty));

        await Listing("fresh", 33.5150, 36.2765, _govA);
        var result = await GetCardsAsync(string.Empty);
        Assert.Equal(["fresh"], Titles(result));
        Assert.Equal("None", result.GetProperty("interestSource").GetString());
    }

    // ── saved searches: private to their owner ─────────────────────────────────────

    [Fact]
    public async Task A_saved_search_shapes_only_its_own_owners_answer()
    {
        await Listing("in-gov-a", 33.5150, 36.2765, _govA);
        await Listing("in-gov-b", 36.2000, 37.1600, _govB);
        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            db.SavedSearches.Add(SavedSearch.Create(_member.Id, null, null, null, null, _govB, null, null, null, ListingType.ForSale,
                null, null, null, null, null, null, null));
            await db.SaveChangesAsync();
        });

        var ownerAnswer = await GetCardsAsync(string.Empty, _factory.AuthedClient(_member.AccessToken));
        Assert.Equal("SavedSearch", ownerAnswer.GetProperty("interestSource").GetString());
        Assert.Equal("in-gov-b", Titles(ownerAnswer)[0]);

        var adminAnswer = await GetCardsAsync(string.Empty, Admin);
        var guestAnswer = await GetCardsAsync(string.Empty);
        Assert.Equal("None", adminAnswer.GetProperty("interestSource").GetString());
        Assert.Equal("None", guestAnswer.GetProperty("interestSource").GetString());

        // The saved search cannot be borrowed through the request: a user id in the query is ignored.
        var spoof = await GetCardsAsync($"?userId={_member.Id}&UserId={_member.Id}");
        Assert.Equal("None", spoof.GetProperty("interestSource").GetString());
    }

    [Fact]
    public async Task A_current_search_beats_the_saved_search_and_the_two_are_not_blended()
    {
        await Listing("in-gov-a", 33.5150, 36.2765, _govA);
        await Listing("in-gov-b", 36.2000, 37.1600, _govB);
        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            db.SavedSearches.Add(SavedSearch.Create(_member.Id, null, null, null, null, _govB, null, null, null, null,
                null, null, null, null, null, null, null));
            await db.SaveChangesAsync();
        });

        var result = await GetCardsAsync($"?governorateId={_govA}", _factory.AuthedClient(_member.AccessToken));

        Assert.Equal("CurrentSearch", result.GetProperty("interestSource").GetString());
        Assert.Equal("in-gov-a", Titles(result)[0]);
    }

    // ── admin: authorization, lifecycle, validation ────────────────────────────────

    [Fact]
    public async Task Every_admin_route_refuses_anonymous_and_ordinary_users()
    {
        var card = await CreateCardAsync(CardBody(), publish: false);
        var id = card.GetProperty("id").GetGuid();
        var routes = new (HttpMethod Method, string Url)[]
        {
            (HttpMethod.Get, "/api/admin/home-cards"),
            (HttpMethod.Get, $"/api/admin/home-cards/{id}"),
            (HttpMethod.Get, $"/api/admin/home-cards/{id}/preview?language=ar"),
            (HttpMethod.Get, $"/api/admin/home-cards/{id}/stats"),
            (HttpMethod.Post, "/api/admin/home-cards"),
            (HttpMethod.Put, $"/api/admin/home-cards/{id}"),
            (HttpMethod.Post, $"/api/admin/home-cards/{id}/publish"),
            (HttpMethod.Post, $"/api/admin/home-cards/{id}/pause"),
            (HttpMethod.Post, $"/api/admin/home-cards/{id}/archive"),
            (HttpMethod.Post, $"/api/admin/home-cards/{id}/unarchive"),
            (HttpMethod.Delete, $"/api/admin/home-cards/{id}"),
            (HttpMethod.Post, $"/api/admin/home-cards/{id}/image"),
            (HttpMethod.Delete, $"/api/admin/home-cards/{id}/image"),
        };

        static HttpContent BodyFor(string url) => url.EndsWith("/image", StringComparison.Ordinal)
            ? new MultipartFormDataContent { { new ByteArrayContent([0x89, 0x50, 0x4E, 0x47]), "file", "x.png" } }
            : JsonContent.Create(CardBody());

        foreach (var (method, url) in routes)
        {
            using var anonymous = new HttpRequestMessage(method, url) { Content = BodyFor(url) };
            var unauthorized = await Anonymous.SendAsync(anonymous);
            Assert.True(unauthorized.StatusCode == HttpStatusCode.Unauthorized, $"{method} {url} -> {(int)unauthorized.StatusCode}");

            using var member = new HttpRequestMessage(method, url) { Content = BodyFor(url) };
            var forbidden = await _factory.AuthedClient(_member.AccessToken).SendAsync(member);
            Assert.True(forbidden.StatusCode == HttpStatusCode.Forbidden, $"{method} {url} -> {(int)forbidden.StatusCode}");
        }
    }

    [Fact]
    public async Task A_published_card_appears_for_visitors_and_a_paused_one_disappears_at_once()
    {
        var card = await CreateCardAsync(CardBody());
        var id = card.GetProperty("id").GetGuid();
        Assert.Equal("Published", card.GetProperty("effectiveStatus").GetString());

        var shown = await GetCardsAsync("?language=ar");
        Assert.Equal(["promo:عرض خاص"], Titles(shown));

        var english = await GetCardsAsync("?language=en");
        Assert.Equal(["promo:Special offer"], Titles(english));

        // No German text was written, so the German visitor does not get an Arabic or machine-translated card.
        Assert.Empty(Slides(await GetCardsAsync("?language=de")));

        Assert.Equal(HttpStatusCode.OK, (await Admin.PostAsync($"/api/admin/home-cards/{id}/pause", null)).StatusCode);
        Assert.Empty(Slides(await GetCardsAsync("?language=ar")));
    }

    [Fact]
    public async Task Mass_assignment_cannot_publish_or_set_server_fields_on_create()
    {
        var response = await Admin.PostAsJsonAsync("/api/admin/home-cards", new
        {
            priority = 10,
            accountAudience = "Everyone",
            badge = "None",
            showCta = false,
            translations = new object[] { new { language = "ar", title = "ع", description = "و" } },
            status = "Published",
            id = Guid.NewGuid(),
            isDeleted = true,
            publishedAt = DateTime.UtcNow,
            createdByUserId = Guid.NewGuid(),
            totals = new { impressions = 9999 }
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var card = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal("Draft", card.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, card.GetProperty("publishedAt").ValueKind);
        Assert.Equal(0, card.GetProperty("totals").GetProperty("impressions").GetInt64());
        Assert.Empty(Slides(await GetCardsAsync("?language=ar")));
    }

    [Fact]
    public async Task An_incomplete_card_cannot_be_published_and_the_answer_lists_every_problem()
    {
        var card = await CreateCardAsync(CardBody(translations: [new { language = "en", title = "T", description = "D", ctaLabel = "Go" }]), publish: false);
        var id = card.GetProperty("id").GetGuid();
        Assert.Contains("ARABIC_REQUIRED", card.GetProperty("publishProblems").EnumerateArray().Select(x => x.GetString()));

        var response = await Admin.PostAsync($"/api/admin/home-cards/{id}/publish", null);
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("ARABIC_REQUIRED", body);
        Assert.Empty(Slides(await GetCardsAsync("?language=en")));
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("//evil.example/x")]
    [InlineData("https://evil.example/x")]
    [InlineData("/api/admin/users")]
    [InlineData("http://hudhudnest.com/x")]
    public async Task Unsafe_links_are_refused_on_save(string link)
    {
        var response = await Admin.PostAsJsonAsync("/api/admin/home-cards", CardBody(link: link));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("LINK_NOT_ALLOWED", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Invalid_fields_are_refused_with_codes()
    {
        var response = await Admin.PostAsJsonAsync("/api/admin/home-cards", CardBody(audience: "Admins", priority: 500));
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("AUDIENCE_INVALID", body);
        Assert.Contains("PRIORITY_INVALID", body);
    }

    [Fact]
    public async Task Schedule_decides_visibility_without_any_background_job()
    {
        var future = await CreateCardAsync(CardBody(start: DateTime.UtcNow.AddDays(2), end: DateTime.UtcNow.AddDays(3)));
        Assert.Equal("Scheduled", future.GetProperty("effectiveStatus").GetString());
        Assert.Empty(Slides(await GetCardsAsync("?language=ar")));

        // Ends in the past: cannot even be published.
        var created = await Admin.PostAsJsonAsync("/api/admin/home-cards", CardBody(end: DateTime.UtcNow.AddMinutes(-5)));
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Admin.PostAsync($"/api/admin/home-cards/{id}/publish", null)).StatusCode);
    }

    [Fact]
    public async Task Audience_and_governorate_targeting_are_decided_on_the_server()
    {
        await CreateCardAsync(CardBody(audience: "Guests"));
        var members = await CreateCardAsync(CardBody(audience: "SignedIn", translations:
            [new { language = "ar", title = "للأعضاء", description = "د", ctaLabel = "ك" }]));
        await CreateCardAsync(CardBody(governorates: [_govB], translations: [new { language = "ar", title = "حلب فقط", description = "د", ctaLabel = "ك" }]));

        var guest = Titles(await GetCardsAsync($"?governorateId={_govA}"));
        Assert.Contains("promo:عرض خاص", guest);
        Assert.DoesNotContain("promo:للأعضاء", guest);
        Assert.DoesNotContain("promo:حلب فقط", guest);

        var member = Titles(await GetCardsAsync($"?governorateId={_govB}", _factory.AuthedClient(_member.AccessToken)));
        Assert.Contains("promo:للأعضاء", member);
        Assert.Contains("promo:حلب فقط", member);
        Assert.DoesNotContain("promo:عرض خاص", member); // "Guests" only
    }

    [Fact]
    public async Task Delete_requires_an_archived_card_and_an_archived_card_never_shows()
    {
        var card = await CreateCardAsync(CardBody());
        var id = card.GetProperty("id").GetGuid();

        var blocked = await Admin.DeleteAsync($"/api/admin/home-cards/{id}");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Contains("CARD_MUST_BE_ARCHIVED", await blocked.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, (await Admin.PostAsync($"/api/admin/home-cards/{id}/archive", null)).StatusCode);
        Assert.Empty(Slides(await GetCardsAsync("?language=ar")));
        Assert.Equal(HttpStatusCode.NoContent, (await Admin.DeleteAsync($"/api/admin/home-cards/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Admin.GetAsync($"/api/admin/home-cards/{id}")).StatusCode);
    }

    [Fact]
    public async Task Preview_returns_the_exact_card_shape_visitors_receive_even_for_a_draft()
    {
        var draft = await CreateCardAsync(CardBody(), publish: false);
        var id = draft.GetProperty("id").GetGuid();

        var preview = await Admin.GetFromJsonAsync<JsonElement>($"/api/admin/home-cards/{id}/preview?language=en");
        Assert.Equal("promo", preview.GetProperty("kind").GetString());
        Assert.Equal("Special offer", preview.GetProperty("promo").GetProperty("title").GetString());

        await Admin.PostAsync($"/api/admin/home-cards/{id}/publish", null);
        var live = Slides(await GetCardsAsync("?language=en")).Single();
        Assert.Equal(preview.GetProperty("promo").GetProperty("title").GetString(), live.GetProperty("promo").GetProperty("title").GetString());
        Assert.Equal(preview.GetProperty("promo").GetProperty("badge").GetString(), live.GetProperty("promo").GetProperty("badge").GetString());
    }

    // ── counters ───────────────────────────────────────────────────────────────────

    private HttpClient Visitor(string id)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Visitor-Id", id);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/130.0 Safari/537.36");
        return client;
    }

    [Fact]
    public async Task Impressions_and_clicks_count_once_per_viewer_per_day_and_feed_the_stats()
    {
        var id = (await CreateCardAsync(CardBody())).GetProperty("id").GetGuid();
        var viewerA = Visitor("visitor-aaaaaaaaaaaaaaaa");
        var viewerB = Visitor("visitor-bbbbbbbbbbbbbbbb");
        var body = JsonContent.Create(new { language = "ar", device = "mobile", governorateId = _govA });

        Assert.True((await (await viewerA.PostAsync($"/api/home-cards/{id}/impression", body)).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("counted").GetBoolean());
        var repeat = await (await viewerA.PostAsync($"/api/home-cards/{id}/impression", JsonContent.Create(new { language = "ar", device = "mobile" }))).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(repeat.GetProperty("counted").GetBoolean());
        await viewerB.PostAsync($"/api/home-cards/{id}/impression", JsonContent.Create(new { language = "en", device = "desktop" }));
        await viewerA.PostAsync($"/api/home-cards/{id}/click", JsonContent.Create(new { language = "ar", device = "mobile" }));

        var stats = await Admin.GetFromJsonAsync<JsonElement>($"/api/admin/home-cards/{id}/stats?days=7");
        var totals = stats.GetProperty("totals");
        Assert.Equal(2, totals.GetProperty("impressions").GetInt64());
        Assert.Equal(1, totals.GetProperty("clicks").GetInt64());
        Assert.Equal(0.5, totals.GetProperty("ctr").GetDouble(), 3);
        Assert.Equal(1, stats.GetProperty("byDevice").EnumerateArray().Single(r => r.GetProperty("key").GetString() == "mobile").GetProperty("impressions").GetInt64());
        Assert.Equal(1, stats.GetProperty("byLanguage").EnumerateArray().Single(r => r.GetProperty("key").GetString() == "en").GetProperty("impressions").GetInt64());
        Assert.Equal(2, stats.GetProperty("daily").EnumerateArray().Sum(d => d.GetProperty("impressions").GetInt64()));
    }

    [Fact]
    public async Task A_concurrent_burst_from_one_viewer_is_counted_exactly_once()
    {
        var id = (await CreateCardAsync(CardBody())).GetProperty("id").GetGuid();
        var viewer = Visitor("burst-viewer-cccccccccccc");

        var results = await Task.WhenAll(Enumerable.Range(0, 25).Select(async _ =>
        {
            var r = await viewer.PostAsync($"/api/home-cards/{id}/impression", JsonContent.Create(new { language = "ar", device = "desktop" }));
            return r.StatusCode == HttpStatusCode.OK
                && (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("counted").GetBoolean();
        }));

        Assert.Equal(1, results.Count(x => x));
        var rows = await _factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().HomeCardEvents.CountAsync(e => e.HomeCardId == id));
        Assert.Equal(1, rows);
    }

    [Fact]
    public async Task Bots_admins_and_unknown_or_hidden_cards_do_not_count()
    {
        var id = (await CreateCardAsync(CardBody())).GetProperty("id").GetGuid();
        var draft = (await CreateCardAsync(CardBody(), publish: false)).GetProperty("id").GetGuid();

        var bot = _factory.CreateClient();
        bot.DefaultRequestHeaders.UserAgent.ParseAdd("Googlebot/2.1");
        var botResult = await (await bot.PostAsync($"/api/home-cards/{id}/impression", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(botResult.GetProperty("counted").GetBoolean());

        var adminClient = _factory.AuthedClient(_admin.AccessToken);
        adminClient.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 Chrome/130.0");
        var adminResult = await (await adminClient.PostAsync($"/api/home-cards/{id}/click", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(adminResult.GetProperty("counted").GetBoolean());

        Assert.Equal(HttpStatusCode.NotFound, (await Visitor("visitor-dddddddddddddddd").PostAsync($"/api/home-cards/{Guid.NewGuid()}/impression", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Visitor("visitor-dddddddddddddddd").PostAsync($"/api/home-cards/{draft}/impression", null)).StatusCode);

        var count = await _factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().HomeCardEvents.CountAsync());
        Assert.Equal(0, count);
    }

    // ── audiences for offices and agents, automatic translation ────────────────────

    [Fact]
    public async Task Offices_and_agents_audiences_reach_only_their_own_roles()
    {
        var office = await _factory.SeedUserAsync("homecards-office", RoleNames.AgencyOwner);
        var colleague = await _factory.SeedUserAsync("homecards-agent-in-office", RoleNames.AgencyAgent);
        var broker = await _factory.SeedUserAsync("homecards-broker", RoleNames.Agent);
        await CreateCardAsync(CardBody(audience: "Offices", translations: [new { language = "ar", title = "للمكاتب", description = "د", ctaLabel = "ك" }]));
        await CreateCardAsync(CardBody(audience: "Agents", translations: [new { language = "ar", title = "للوكلاء", description = "د", ctaLabel = "ك" }]));

        string[] For(JsonElement root) => Titles(root).Where(t => t.StartsWith("promo:")).ToArray();

        var asOffice = For(await GetCardsAsync("?language=ar", _factory.AuthedClient(office.AccessToken)));
        Assert.Equal(["promo:للمكاتب"], asOffice);

        foreach (var agent in new[] { colleague, broker })
            Assert.Equal(["promo:للوكلاء"], For(await GetCardsAsync("?language=ar", _factory.AuthedClient(agent.AccessToken))));

        Assert.Empty(For(await GetCardsAsync("?language=ar", _factory.AuthedClient(_member.AccessToken))));
        Assert.Empty(For(await GetCardsAsync("?language=ar")));
    }

    private static object[] AutoEnglish(string title = "عرض الشتاء", string description = "خصم خاص للمكاتب", string cta = "اكتشف") =>
    [
        new { language = "ar", title, description, ctaLabel = cta },
        new { language = "en", title = "", description = "", ctaLabel = (string?)null, isAuto = true }
    ];

    [Fact]
    public async Task A_language_marked_automatic_is_translated_from_arabic_stored_and_served()
    {
        var card = await CreateCardAsync(CardBody(translations: AutoEnglish()));
        var en = card.GetProperty("translations").EnumerateArray().Single(t => t.GetProperty("language").GetString() == "en");
        Assert.True(en.GetProperty("isAuto").GetBoolean());
        Assert.Equal("[en] عرض الشتاء", en.GetProperty("title").GetString());
        Assert.Equal("[en] اكتشف", en.GetProperty("ctaLabel").GetString());
        Assert.Equal(1, _translator.Calls);

        // Visitors read the stored translation in their own language; nothing is translated while they browse.
        Assert.Contains("promo:[en] عرض الشتاء", Titles(await GetCardsAsync("?language=en")));
        Assert.Equal(1, _translator.Calls);
    }

    [Fact]
    public async Task Saving_again_with_the_same_arabic_does_not_translate_again_and_new_arabic_does()
    {
        var card = await CreateCardAsync(CardBody(translations: AutoEnglish()), publish: false);
        var id = card.GetProperty("id").GetGuid();
        Assert.Equal(1, _translator.Calls);

        var same = await Admin.PutAsJsonAsync($"/api/admin/home-cards/{id}", CardBody(translations: AutoEnglish()));
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        Assert.Equal(1, _translator.Calls);

        var changed = await Admin.PutAsJsonAsync($"/api/admin/home-cards/{id}", CardBody(translations: AutoEnglish(title: "عرض الصيف")));
        var json = await changed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, _translator.Calls);
        Assert.Equal("[en] عرض الصيف", json.GetProperty("translations").EnumerateArray().Single(t => t.GetProperty("language").GetString() == "en").GetProperty("title").GetString());
    }

    [Fact]
    public async Task Editing_a_translation_by_hand_makes_it_manual()
    {
        var card = await CreateCardAsync(CardBody(translations: AutoEnglish()), publish: false);
        var id = card.GetProperty("id").GetGuid();

        var edited = await Admin.PutAsJsonAsync($"/api/admin/home-cards/{id}", CardBody(translations:
        [
            new { language = "ar", title = "عرض الشتاء", description = "خصم خاص للمكاتب", ctaLabel = "اكتشف" },
            new { language = "en", title = "Winter deal", description = "Our own words", ctaLabel = "Open", isAuto = false }
        ]));
        var json = await edited.Content.ReadFromJsonAsync<JsonElement>();
        var en = json.GetProperty("translations").EnumerateArray().Single(t => t.GetProperty("language").GetString() == "en");
        Assert.False(en.GetProperty("isAuto").GetBoolean());
        Assert.Equal("Winter deal", en.GetProperty("title").GetString());
        Assert.Equal(1, _translator.Calls); // nothing new was sent to the provider
    }

    [Fact]
    public async Task Without_a_translation_provider_the_save_is_refused_with_the_language_and_nothing_is_stored()
    {
        _translator.Available = false;
        var response = await Admin.PostAsJsonAsync("/api/admin/home-cards", CardBody(translations: AutoEnglish()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("TRANSLATION_UNAVAILABLE:en", body);

        var list = await (await Admin.GetAsync("/api/admin/home-cards")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, list.GetArrayLength());
    }

    [Fact]
    public async Task Automatic_translation_without_an_arabic_text_is_refused()
    {
        var response = await Admin.PostAsJsonAsync("/api/admin/home-cards", CardBody(translations:
            [new { language = "en", title = "", description = "", ctaLabel = (string?)null, isAuto = true }]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("TRANSLATION_NEEDS_ARABIC", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, _translator.Calls);
    }
}
