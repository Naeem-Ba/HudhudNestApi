using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Locations;

namespace HudhudNestApi.Infrastructure.Locations;

/// <summary>
/// OpenStreetMap Nominatim, used within its policy: identified by contact address, one request per second, no
/// as-you-type calls (the API only calls it on an explicit map search or a settled pin), results cached, a
/// circuit breaker around failures, and OpenStreetMap credited in every answer that used it.
/// </summary>
public sealed class NominatimGeocodingProvider : IGeocodingProvider
{
    public const string ProviderName = "nominatim";
    private static readonly JsonSerializerOptions CacheJson = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly IDistributedCache _cache;
    private readonly IOptionsMonitor<GeocodingOptions> _options;
    private readonly GeocodingThrottle _throttle;
    private readonly GeocodingCircuitBreaker _breaker;
    private readonly ILogger<NominatimGeocodingProvider> _logger;

    public NominatimGeocodingProvider(
        HttpClient http, IDistributedCache cache, IOptionsMonitor<GeocodingOptions> options,
        GeocodingThrottle throttle, GeocodingCircuitBreaker breaker, ILogger<NominatimGeocodingProvider> logger)
    {
        _http = http;
        _cache = cache;
        _options = options;
        _throttle = throttle;
        _breaker = breaker;
        _logger = logger;

        var o = options.CurrentValue;
        if (o.Enabled && o.UsesPublicNominatim && string.IsNullOrWhiteSpace(o.ContactEmail)
            && Interlocked.Exchange(ref _contactWarned, 1) == 0)
        {
            // Without this line an operator who enabled the provider would only see "disabled" answers and no reason why.
            _logger.LogWarning("Geocoding is enabled for the public Nominatim instance but Geocoding:ContactEmail is empty; " +
                               "the provider stays off until a contact address is configured (OSM usage policy).");
        }
    }

    private static int _contactWarned;

    public string Name => ProviderName;

    public bool IsEnabled
    {
        get
        {
            var o = _options.CurrentValue;
            if (!o.Enabled) return false;
            // The public instance may not be used anonymously.
            return !o.UsesPublicNominatim || !string.IsNullOrWhiteSpace(o.ContactEmail);
        }
    }

    public async Task<ProviderResult<IReadOnlyList<ProviderPlace>>> SearchAsync(
        string query, string countryCode, string language, CancellationToken ct = default)
    {
        IReadOnlyList<ProviderPlace> empty = Array.Empty<ProviderPlace>();
        if (!IsEnabled) return new(empty, ProviderStatus.Disabled);

        var o = _options.CurrentValue;
        var key = $"geo:nom:s:{language}:{countryCode.ToLowerInvariant()}:{Hash(LocationTextNormalizer.Normalize(query))}";
        if (await TryGetAsync<List<ProviderPlace>>(key, ct) is { } cached)
            return new(cached, ProviderStatus.Ok, FromCache: true);

        var url = $"search?format=jsonv2&addressdetails=1&limit=8&dedupe=1&q={Uri.EscapeDataString(query)}" +
                  $"&countrycodes={Uri.EscapeDataString(countryCode.ToLowerInvariant())}&accept-language={Uri.EscapeDataString(language)}{EmailParam(o)}";

        var (status, json) = await GetJsonAsync(url, ct);
        if (json is null) return new(empty, status);

        var places = ParseArray(json.Value);
        await SetAsync(key, places, places.Count == 0 ? TimeSpan.FromMinutes(o.NegativeCacheMinutes) : TimeSpan.FromHours(o.SearchCacheHours), ct);
        return new(places, ProviderStatus.Ok);
    }

    public async Task<ProviderResult<ProviderPlace?>> ReverseAsync(
        decimal latitude, decimal longitude, string language, CancellationToken ct = default)
    {
        if (!IsEnabled) return new(null, ProviderStatus.Disabled);

        var o = _options.CurrentValue;
        // About 11 m: nearby pins share an answer, which keeps the number of provider calls (and the cost) down.
        var lat = decimal.Round(latitude, 4);
        var lng = decimal.Round(longitude, 4);
        var key = $"geo:nom:r:{language}:{lat.ToString(CultureInfo.InvariantCulture)}:{lng.ToString(CultureInfo.InvariantCulture)}";

        var cached = await TryGetAsync<ReverseCacheEntry>(key, ct);
        if (cached is not null) return new(cached.Place, ProviderStatus.Ok, FromCache: true);

        var url = $"reverse?format=jsonv2&addressdetails=1&zoom=18&lat={lat.ToString(CultureInfo.InvariantCulture)}" +
                  $"&lon={lng.ToString(CultureInfo.InvariantCulture)}&accept-language={Uri.EscapeDataString(language)}{EmailParam(o)}";

        var (status, json) = await GetJsonAsync(url, ct);
        if (json is null) return new(null, status);

        ProviderPlace? place = null;
        if (json.Value.ValueKind == JsonValueKind.Object && !json.Value.TryGetProperty("error", out _))
            place = ParsePlace(json.Value);

        await SetAsync(key, new ReverseCacheEntry(place), place is null ? TimeSpan.FromMinutes(o.NegativeCacheMinutes) : TimeSpan.FromHours(o.ReverseCacheHours), ct);
        return new(place, ProviderStatus.Ok);
    }

    private sealed record ReverseCacheEntry(ProviderPlace? Place);

    private static string EmailParam(GeocodingOptions o) =>
        string.IsNullOrWhiteSpace(o.ContactEmail) ? string.Empty : $"&email={Uri.EscapeDataString(o.ContactEmail)}";

    private async Task<(string Status, JsonElement? Json)> GetJsonAsync(string relativeUrl, CancellationToken ct)
    {
        if (!_breaker.TryEnter()) return (ProviderStatus.Unavailable, null);

        using var turn = await _throttle.AcquireAsync(ct);
        if (turn is null) return (ProviderStatus.RateLimited, null);

        var o = _options.CurrentValue;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(o.TimeoutSeconds));

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, relativeUrl);
            using var response = await _http.SendAsync(request, timeout.Token);

            if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                _breaker.Failure();
                _logger.LogWarning("Geocoder answered 429; backing off.");
                return (ProviderStatus.RateLimited, null);
            }

            if (!response.IsSuccessStatusCode)
            {
                _breaker.Failure();
                _logger.LogWarning("Geocoder answered {Status}.", (int)response.StatusCode);
                return (ProviderStatus.Unavailable, null);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
            _breaker.Success();
            return (ProviderStatus.Ok, doc.RootElement.Clone());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or JsonException)
        {
            _breaker.Failure();
            _logger.LogWarning(ex, "Geocoder call failed.");
            return (ProviderStatus.Unavailable, null);
        }
    }

    internal static List<ProviderPlace> ParseArray(JsonElement root)
    {
        var places = new List<ProviderPlace>();
        if (root.ValueKind != JsonValueKind.Array) return places;

        foreach (var item in root.EnumerateArray())
        {
            var place = ParsePlace(item);
            if (place is not null && places.All(p => p.PlaceId != place.PlaceId)) places.Add(place);
        }
        return places;
    }

    /// <summary>Reduces a Nominatim result to the catalog's levels. Results that are not a governorate/city/district/neighborhood/street are dropped.</summary>
    internal static ProviderPlace? ParsePlace(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object) return null;
        if (!TryDecimal(item, "lat", out var lat) || !TryDecimal(item, "lon", out var lng)) return null;
        if (lat is < -90 or > 90 || lng is < -180 or > 180) return null;

        var osmType = Str(item, "osm_type");
        var osmId = item.TryGetProperty("osm_id", out var idEl) ? idEl.ToString() : null;
        if (string.IsNullOrEmpty(osmType) || string.IsNullOrEmpty(osmId)) return null;
        var placeId = $"{char.ToUpperInvariant(osmType[0])}{osmId}";

        var category = Str(item, "category") ?? Str(item, "class");
        var type = Str(item, "type");
        var addressType = Str(item, "addresstype");
        var name = Str(item, "name");
        var display = Str(item, "display_name") ?? name ?? string.Empty;

        var parts = new List<ProviderAddressPart>();
        string? road = null;
        if (item.TryGetProperty("address", out var address) && address.ValueKind == JsonValueKind.Object)
        {
            AddPart(parts, address, "state", "Governorate");
            AddPart(parts, address, "province", "Governorate");
            AddPart(parts, address, "county", "District");
            AddPart(parts, address, "city_district", "District");
            AddPart(parts, address, "district", "District");
            AddPart(parts, address, "city", "City");
            AddPart(parts, address, "town", "City");
            AddPart(parts, address, "village", "City");
            AddPart(parts, address, "municipality", "City");
            AddPart(parts, address, "suburb", "Neighborhood");
            AddPart(parts, address, "neighbourhood", "Neighborhood");
            AddPart(parts, address, "quarter", "Neighborhood");
            road = Str(address, "road");
            if (road is not null) parts.Add(new ProviderAddressPart("Street", road));
        }

        var catalogType = Classify(category, type, addressType);
        if (catalogType is null) return null;

        var placeName = catalogType == "Street" ? (name ?? road) : name;
        if (string.IsNullOrWhiteSpace(placeName)) return null;

        return new ProviderPlace(ProviderName, placeId, catalogType, placeName.Trim(), display, lat, lng, parts, "ODbL-1.0");
    }

    private static string? Classify(string? category, string? type, string? addressType)
    {
        if (category == "highway" || addressType == "road") return "Street";
        return (addressType ?? type) switch
        {
            "state" or "province" or "region" => "Governorate",
            "city" or "town" or "village" or "municipality" or "hamlet" => "City",
            "county" or "city_district" or "district" or "borough" => "District",
            "suburb" or "neighbourhood" or "quarter" or "residential" => "Neighborhood",
            _ => null
        };
    }

    private static void AddPart(List<ProviderAddressPart> parts, JsonElement address, string field, string type)
    {
        var value = Str(address, field);
        if (!string.IsNullOrWhiteSpace(value) && parts.All(p => p.Type != type))
            parts.Add(new ProviderAddressPart(type, value.Trim()));
    }

    private static string? Str(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool TryDecimal(JsonElement el, string name, out decimal value)
    {
        value = 0;
        if (!el.TryGetProperty(name, out var v)) return false;
        return v.ValueKind switch
        {
            JsonValueKind.String => decimal.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value),
            JsonValueKind.Number => v.TryGetDecimal(out value),
            _ => false
        };
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..24];

    private async Task<T?> TryGetAsync<T>(string key, CancellationToken ct) where T : class
    {
        try
        {
            var bytes = await _cache.GetAsync(key, ct);
            return bytes is { Length: > 0 } ? JsonSerializer.Deserialize<T>(bytes, CacheJson) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Geocoding cache read failed; continuing without it.");
            return null;
        }
    }

    private async Task SetAsync<T>(string key, T value, TimeSpan ttl, CancellationToken ct)
    {
        try
        {
            await _cache.SetAsync(key, JsonSerializer.SerializeToUtf8Bytes(value, CacheJson),
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Geocoding cache write failed; continuing without it.");
        }
    }
}
