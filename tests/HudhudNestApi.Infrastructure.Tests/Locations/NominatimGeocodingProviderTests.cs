using System.Net;
using System.Text;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Locations;
using HudhudNestApi.Infrastructure.Locations;

namespace HudhudNestApi.Infrastructure.Tests.Locations;

/// <summary>
/// The Nominatim adapter against a stub HTTP handler: what it asks for (policy: contact address, country filter),
/// how it reads answers (levels, bad data), and how it protects the app (cache, throttle, circuit breaker, failures).
/// No network is used.
/// </summary>
public sealed class NominatimGeocodingProviderTests
{
    private const string StreetAnswer = """
        [{"place_id":1,"osm_type":"way","osm_id":4242,"lat":"33.5101","lon":"36.2754","category":"highway","type":"residential",
          "addresstype":"road","name":"شارع الأمين","display_name":"شارع الأمين، المزة، دمشق، سوريا",
          "address":{"road":"شارع الأمين","suburb":"المزة","city":"دمشق","state":"محافظة دمشق","country":"سوريا","country_code":"sy"}}]
        """;

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<Uri> Calls { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add(request.RequestUri!);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class MemoryCache : IDistributedCache
    {
        public Dictionary<string, (byte[] Value, TimeSpan? Ttl)> Items { get; } = new();
        public bool Broken { get; set; }

        public byte[]? Get(string key) => Broken ? throw new InvalidOperationException("cache down") : Items.TryGetValue(key, out var v) ? v.Value : null;
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => Task.FromResult(Get(key));
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) =>
            Items[key] = Broken ? throw new InvalidOperationException("cache down") : (value, options.AbsoluteExpirationRelativeToNow);
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) { Set(key, value, options); return Task.CompletedTask; }
        public void Refresh(string key) { }
        public Task RefreshAsync(string key, CancellationToken token = default) => Task.CompletedTask;
        public void Remove(string key) => Items.Remove(key);
        public Task RemoveAsync(string key, CancellationToken token = default) { Remove(key); return Task.CompletedTask; }
    }

    private sealed class Monitor(GeocodingOptions options) : IOptionsMonitor<GeocodingOptions>
    {
        public GeocodingOptions CurrentValue => options;
        public GeocodingOptions Get(string? name) => options;
        public IDisposable? OnChange(Action<GeocodingOptions, string?> listener) => null;
    }

    private sealed record Rig(NominatimGeocodingProvider Provider, Handler Handler, MemoryCache Cache, GeocodingCircuitBreaker Breaker, GeocodingOptions Options);

    private static Rig Make(Func<HttpRequestMessage, HttpResponseMessage>? respond = null, Action<GeocodingOptions>? configure = null)
    {
        var options = new GeocodingOptions
        {
            Enabled = true,
            ContactEmail = "ops@example.org",
            MinIntervalMilliseconds = 0,
            MaxQueueWaitMilliseconds = 1000,
            TimeoutSeconds = 2
        };
        configure?.Invoke(options);

        var handler = new Handler(respond ?? (_ => Json(StreetAnswer)));
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://nominatim.example.test/") };
        var monitor = new Monitor(options);
        var cache = new MemoryCache();
        var breaker = new GeocodingCircuitBreaker(monitor);
        var provider = new NominatimGeocodingProvider(http, cache, monitor, new GeocodingThrottle(monitor), breaker, NullLogger<NominatimGeocodingProvider>.Instance);
        return new Rig(provider, handler, cache, breaker, options);
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    // ── policy ──────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Off by default: nothing is sent when the provider is not enabled")]
    public async Task Disabled_ByDefault()
    {
        var rig = Make(configure: o => o.Enabled = false);

        var result = await rig.Provider.SearchAsync("شارع الأمين", "SY", "ar");

        Assert.Equal(ProviderStatus.Disabled, result.Status);
        Assert.Empty(rig.Handler.Calls);
        Assert.False(rig.Provider.IsEnabled);
    }

    [Fact(DisplayName = "The public OpenStreetMap instance is refused without a contact address (its usage policy)")]
    public async Task PublicInstance_NeedsContact()
    {
        var rig = Make(configure: o => { o.BaseUrl = "https://nominatim.openstreetmap.org"; o.ContactEmail = " "; });

        Assert.False(rig.Provider.IsEnabled);
        Assert.Equal(ProviderStatus.Disabled, (await rig.Provider.ReverseAsync(33.5m, 36.3m, "ar")).Status);
        Assert.Empty(rig.Handler.Calls);
    }

    [Fact(DisplayName = "A self-hosted instance does not need a contact address")]
    public void SelfHosted_NoContact()
    {
        var rig = Make(configure: o => { o.BaseUrl = "https://geo.internal.example"; o.ContactEmail = null; });
        Assert.True(rig.Provider.IsEnabled);
    }

    [Fact(DisplayName = "Search asks for Syria only, in the UI language, with the contact address")]
    public async Task Search_RequestShape()
    {
        var rig = Make();

        await rig.Provider.SearchAsync("شارع الأمين", "SY", "ar");

        var url = Assert.Single(rig.Handler.Calls).PathAndQuery;
        Assert.StartsWith("/search?", url);
        Assert.Contains("countrycodes=sy", url);
        Assert.Contains("accept-language=ar", url);
        Assert.Contains("addressdetails=1", url);
        Assert.Contains("email=ops%40example.org", url);
        Assert.Contains("q=" + Uri.EscapeDataString("شارع الأمين"), url);
    }

    // ── reading answers ─────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "A street answer becomes a Street place with its governorate / neighborhood / city / road chain and the ODbL licence")]
    public async Task Search_ParsesStreet()
    {
        var rig = Make();

        var result = await rig.Provider.SearchAsync("الأمين", "SY", "ar");

        Assert.Equal(ProviderStatus.Ok, result.Status);
        var place = Assert.Single(result.Value);
        Assert.Equal("Street", place.Type);
        Assert.Equal("شارع الأمين", place.Name);
        Assert.Equal("W4242", place.PlaceId);
        Assert.Equal("nominatim", place.Provider);
        Assert.Equal("ODbL-1.0", place.License);
        Assert.Equal(33.5101m, place.Latitude);
        Assert.Contains(place.Address, a => a is { Type: "Governorate", Name: "محافظة دمشق" });
        Assert.Contains(place.Address, a => a is { Type: "Neighborhood", Name: "المزة" });
        Assert.Contains(place.Address, a => a is { Type: "City", Name: "دمشق" });
        Assert.Contains(place.Address, a => a is { Type: "Street", Name: "شارع الأمين" });
    }

    [Theory(DisplayName = "Results that are not a place level of the catalog, or are malformed, are dropped")]
    [InlineData("""[{"osm_type":"node","osm_id":1,"lat":"33.5","lon":"36.3","category":"shop","type":"bakery","name":"مخبز"}]""")]
    [InlineData("""[{"osm_type":"way","osm_id":1,"lat":"95","lon":"36.3","category":"highway","type":"residential","name":"شارع"}]""")]
    [InlineData("""[{"osm_type":"way","osm_id":1,"lat":"abc","lon":"36.3","category":"highway","type":"residential","name":"شارع"}]""")]
    [InlineData("""[{"lat":"33.5","lon":"36.3","category":"highway","type":"residential","name":"شارع"}]""")]
    [InlineData("""[{"osm_type":"way","osm_id":1,"lat":"33.5","lon":"36.3","category":"highway","type":"residential"}]""")]
    [InlineData("""{"not":"a list"}""")]
    [InlineData("[]")]
    public async Task Search_DropsUnusableResults(string answer)
    {
        var rig = Make(_ => Json(answer));

        var result = await rig.Provider.SearchAsync("x", "SY", "ar");

        Assert.Equal(ProviderStatus.Ok, result.Status);
        Assert.Empty(result.Value);
    }

    [Fact(DisplayName = "The same place twice in one answer is returned once")]
    public async Task Search_DedupesByPlaceId()
    {
        var one = StreetAnswer.Trim()[1..^1];
        var rig = Make(_ => Json($"[{one},{one}]"));

        Assert.Single((await rig.Provider.SearchAsync("x", "SY", "ar")).Value);
    }

    [Theory(DisplayName = "Nominatim place kinds map to the catalog levels")]
    [InlineData("boundary", "administrative", "state", "Governorate")]
    [InlineData("place", "city", "city", "City")]
    [InlineData("place", "town", "town", "City")]
    [InlineData("boundary", "administrative", "city_district", "District")]
    [InlineData("place", "suburb", "suburb", "Neighborhood")]
    [InlineData("place", "neighbourhood", "neighbourhood", "Neighborhood")]
    public async Task Search_ClassifiesLevels(string category, string type, string addressType, string expected)
    {
        var json = $$"""[{"osm_type":"relation","osm_id":9,"lat":"33.5","lon":"36.3","category":"{{category}}","type":"{{type}}","addresstype":"{{addressType}}","name":"اسم"}]""";
        var rig = Make(_ => Json(json));

        var place = Assert.Single((await rig.Provider.SearchAsync("x", "SY", "ar")).Value);
        Assert.Equal(expected, place.Type);
    }

    // ── cache ───────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "A repeated search is answered from the cache: one provider call, however often it is asked")]
    public async Task Search_Cached()
    {
        var rig = Make();

        var first = await rig.Provider.SearchAsync("شارع الأمين", "SY", "ar");
        var second = await rig.Provider.SearchAsync("  شارع الأمين ", "SY", "ar");

        Assert.Single(rig.Handler.Calls);
        Assert.False(first.FromCache);
        Assert.True(second.FromCache);
        Assert.Single(second.Value);
    }

    [Fact(DisplayName = "A different language is a different cache entry")]
    public async Task Search_CacheIsPerLanguage()
    {
        var rig = Make();
        await rig.Provider.SearchAsync("الأمين", "SY", "ar");
        await rig.Provider.SearchAsync("الأمين", "SY", "en");
        Assert.Equal(2, rig.Handler.Calls.Count);
    }

    [Fact(DisplayName = "An empty answer is cached only briefly, so a place added to the map later is found soon")]
    public async Task Search_NegativeCacheIsShort()
    {
        var rig = Make(_ => Json("[]"), o => { o.NegativeCacheMinutes = 15; o.SearchCacheHours = 168; });

        await rig.Provider.SearchAsync("لا شيء", "SY", "ar");

        Assert.Equal(TimeSpan.FromMinutes(15), Assert.Single(rig.Cache.Items).Value.Ttl);
    }

    [Fact(DisplayName = "Nearby pins share one reverse lookup (coordinates are rounded to about 11 m)")]
    public async Task Reverse_NearbyPinsShareACall()
    {
        var rig = Make(_ => Json(StreetAnswer.Trim()[1..^1]));

        var a = await rig.Provider.ReverseAsync(33.51012m, 36.27541m, "ar");
        var b = await rig.Provider.ReverseAsync(33.51014m, 36.27544m, "ar");

        Assert.Single(rig.Handler.Calls);
        Assert.Equal("Street", a.Value!.Type);
        Assert.True(b.FromCache);
        Assert.Contains("/reverse?", rig.Handler.Calls[0].PathAndQuery);
    }

    [Fact(DisplayName = "A pin in the middle of nowhere ('error' answer) is a successful, empty result")]
    public async Task Reverse_NothingThere()
    {
        var rig = Make(_ => Json("""{"error":"Unable to geocode"}"""));

        var result = await rig.Provider.ReverseAsync(10m, 10m, "ar");

        Assert.Equal(ProviderStatus.Ok, result.Status);
        Assert.Null(result.Value);
    }

    [Fact(DisplayName = "A broken cache never breaks a lookup")]
    public async Task BrokenCache_IsIgnored()
    {
        var rig = Make();
        rig.Cache.Broken = true;

        var result = await rig.Provider.SearchAsync("الأمين", "SY", "ar");

        Assert.Equal(ProviderStatus.Ok, result.Status);
        Assert.Single(result.Value);
    }

    // ── failures ────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "HTTP 429 is reported as rate-limited and is not cached")]
    public async Task RateLimited()
    {
        var rig = Make(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));

        var result = await rig.Provider.SearchAsync("x", "SY", "ar");

        Assert.Equal(ProviderStatus.RateLimited, result.Status);
        Assert.Empty(result.Value);
        Assert.Empty(rig.Cache.Items);
    }

    [Fact(DisplayName = "A server error is 'unavailable' and is not cached; malformed JSON likewise")]
    public async Task ServerError_And_BadJson()
    {
        var failing = Make(_ => new HttpResponseMessage(HttpStatusCode.BadGateway));
        Assert.Equal(ProviderStatus.Unavailable, (await failing.Provider.SearchAsync("x", "SY", "ar")).Status);
        Assert.Empty(failing.Cache.Items);

        var garbage = Make(_ => Json("<html>not json</html>"));
        Assert.Equal(ProviderStatus.Unavailable, (await garbage.Provider.SearchAsync("x", "SY", "ar")).Status);
    }

    [Fact(DisplayName = "A network error is 'unavailable', never an exception")]
    public async Task NetworkError()
    {
        var rig = Make(_ => throw new HttpRequestException("connection refused"));
        Assert.Equal(ProviderStatus.Unavailable, (await rig.Provider.SearchAsync("x", "SY", "ar")).Status);
    }

    [Fact(DisplayName = "After the failure threshold the breaker opens and the provider is not called again")]
    public async Task CircuitBreaker_Opens()
    {
        var rig = Make(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError), o => { o.CircuitFailureThreshold = 3; o.CircuitOpenSeconds = 60; });

        for (var i = 0; i < 3; i++)
            Assert.Equal(ProviderStatus.Unavailable, (await rig.Provider.SearchAsync($"q{i}", "SY", "ar")).Status);
        Assert.Equal(3, rig.Handler.Calls.Count);
        Assert.True(rig.Breaker.IsOpen);

        var refused = await rig.Provider.SearchAsync("q-after", "SY", "ar");

        Assert.Equal(ProviderStatus.Unavailable, refused.Status);
        Assert.Equal(3, rig.Handler.Calls.Count); // the fourth never left the process
    }

    [Fact(DisplayName = "A success closes the breaker again")]
    public async Task CircuitBreaker_ResetsOnSuccess()
    {
        var healthy = false;
        var rig = Make(_ => healthy ? Json(StreetAnswer) : new HttpResponseMessage(HttpStatusCode.InternalServerError), o => o.CircuitFailureThreshold = 5);

        await rig.Provider.SearchAsync("a", "SY", "ar");
        await rig.Provider.SearchAsync("b", "SY", "ar");
        healthy = true;
        Assert.Equal(ProviderStatus.Ok, (await rig.Provider.SearchAsync("c", "SY", "ar")).Status);
        healthy = false;
        await rig.Provider.SearchAsync("d", "SY", "ar");
        await rig.Provider.SearchAsync("e", "SY", "ar");

        Assert.False(rig.Breaker.IsOpen); // two failures after the reset, not four in a row
    }

    [Fact(DisplayName = "A caller that cancels gets the cancellation, not a fake 'unavailable'")]
    public async Task Cancellation_Propagates()
    {
        var rig = Make();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Provider.SearchAsync("x", "SY", "ar", cts.Token));
    }

    // ── throttle ────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Calls closer together than the minimum interval wait their turn (policy: one request per second)")]
    public async Task Throttle_SpacesRequests()
    {
        var rig = Make(_ => Json("[]"), o => { o.MinIntervalMilliseconds = 150; o.MaxQueueWaitMilliseconds = 2000; });

        var started = DateTimeOffset.UtcNow;
        await rig.Provider.SearchAsync("one", "SY", "ar");
        await rig.Provider.SearchAsync("two", "SY", "ar");
        var elapsed = DateTimeOffset.UtcNow - started;

        Assert.True(elapsed >= TimeSpan.FromMilliseconds(130), $"two calls took only {elapsed.TotalMilliseconds:0} ms");
    }

    [Fact(DisplayName = "A call that would wait longer than the queue limit is refused as rate-limited instead of piling up")]
    public async Task Throttle_RefusesLongWaits()
    {
        var rig = Make(_ => Json("[]"), o => { o.MinIntervalMilliseconds = 5000; o.MaxQueueWaitMilliseconds = 100; });

        await rig.Provider.SearchAsync("one", "SY", "ar");
        var second = await rig.Provider.SearchAsync("two", "SY", "ar");

        Assert.Equal(ProviderStatus.RateLimited, second.Status);
        Assert.Single(rig.Handler.Calls);
    }

    [Fact(DisplayName = "Cache hits do not use the throttle at all")]
    public async Task Throttle_NotUsedForCacheHits()
    {
        var rig = Make(configure: o => { o.MinIntervalMilliseconds = 5000; o.MaxQueueWaitMilliseconds = 100; });

        await rig.Provider.SearchAsync("same", "SY", "ar");
        var again = await rig.Provider.SearchAsync("same", "SY", "ar");

        Assert.Equal(ProviderStatus.Ok, again.Status);
        Assert.True(again.FromCache);
    }
}
