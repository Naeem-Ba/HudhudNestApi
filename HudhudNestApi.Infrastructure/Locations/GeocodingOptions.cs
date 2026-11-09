namespace HudhudNestApi.Infrastructure.Locations;

/// <summary>
/// Settings of the external geocoder (section "Geocoding"). Off by default: the catalog works alone, and the public
/// Nominatim service may only be used with an identifying contact address and at most one request per second
/// (https://operations.osmfoundation.org/policies/nominatim/).
/// </summary>
public sealed class GeocodingOptions
{
    public const string SectionName = "Geocoding";

    public bool Enabled { get; set; }
    public string Provider { get; set; } = "Nominatim";
    public string BaseUrl { get; set; } = "https://nominatim.openstreetmap.org";

    /// <summary>Required by the Nominatim usage policy; sent in the User-Agent and as the email parameter.</summary>
    public string? ContactEmail { get; set; }

    public int TimeoutSeconds { get; set; } = 4;

    /// <summary>Minimum gap between two requests to the provider from this process (policy: 1 request per second).</summary>
    public int MinIntervalMilliseconds { get; set; } = 1100;

    /// <summary>A request that would wait longer than this for its turn is refused with "rate_limited" instead.</summary>
    public int MaxQueueWaitMilliseconds { get; set; } = 2500;

    public int SearchCacheHours { get; set; } = 168;
    public int ReverseCacheHours { get; set; } = 720;
    public int NegativeCacheMinutes { get; set; } = 60;

    public int CircuitFailureThreshold { get; set; } = 5;
    public int CircuitOpenSeconds { get; set; } = 60;

    /// <summary>True when the public OpenStreetMap instance is configured (it demands the contact address).</summary>
    public bool UsesPublicNominatim =>
        BaseUrl.Contains("nominatim.openstreetmap.org", StringComparison.OrdinalIgnoreCase);
}
