using Microsoft.AspNetCore.OutputCaching;
using HudhudNestApi.Application.Common.Caching;

namespace HudhudNestApi.Configuration;

public static class OutputCacheRegistration
{
    public const string MarketInsightsPolicy = "market-insights";
    public const string PriceEstimatesPolicy = "price-estimates";
    public const string PublicPropertyMapPolicy = "public-property-map";
    public const string PublicPropertyListPolicy = "public-property-list";
    public const string PublicPropertyDetailsPolicy = "public-property-details";
    public const string PublicPropertyGeoSearchPolicy = "public-property-geo-search";
    public const string PublicPropertyFloorsPolicy = "public-property-floors";

    public const string AnalyticsTag = "analytics";

    /// <summary>
    /// How long a fresh response may be served again before the server recomputes it. Shared
    /// with PropertiesController, which sets a browser/CDN Cache-Control: max-age of the same
    /// duration (OutputCache itself never sends that header -- see AnalyticsController's doc
    /// comment on why [OutputCache] replaced [ResponseCache]). Reusing the exact same duration
    /// for the browser-facing header is deliberate, not arbitrary: this server-side TTL is
    /// already the staleness window the system accepts for every visitor regardless of a
    /// single browser's own cache (two different users within the same window already see the
    /// same cached snapshot), so a browser honoring the identical window adds no staleness
    /// exposure beyond what's already designed in -- it only skips a round trip for requests
    /// that would have returned the same cached answer anyway.
    /// </summary>
    public static readonly TimeSpan PublicPropertyListMaxAge = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan PublicPropertyDetailsMaxAge = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Every camelCase query-string name PropertyFilterDto binds from GetAll's [FromQuery]
    /// parameter, used both to configure PublicPropertyListPolicy's SetVaryByQuery below and by
    /// OutputCacheVaryByQueryTests (reflects over PropertyFilterDto's public settable properties)
    /// to keep the two in sync. Do not edit SetVaryByQuery directly below -- add the property to
    /// PropertyFilterDto, add its camelCase name here, and the test enforces nothing is missed
    /// again the way it was before (session audit, 2026-10: searchTerm/governorateId/districtId/
    /// neighborhoodId/propertyTypeId/currencyCode/agencyId were silently left out, so two
    /// requests differing only in one of those params could collide on the same cache entry).
    /// </summary>
    public static readonly string[] PublicPropertyListVaryByQueryParams =
    [
        "page",
        "pageSize",
        "searchTerm",
        "placeText",
        "countryCode",
        "city",
        "region",
        "governorateId",
        "districtId",
        "neighborhoodId",
        "locationId",
        "propertyTypeId",
        "listingType",
        "status",
        "condition",
        "minPrice",
        "maxPrice",
        "currencyCode",
        "minRooms",
        "maxRooms",
        "minArea",
        "maxArea",
        "floorFrom",
        "floorTo",
        "floorMode",
        "hasBalcony",
        "hasElevator",
        "hasParkingSpace",
        "amenityIds",
        "ownerId",
        "agencyId",
        "interestGovernorateIds",
        "datePreset",
        "dateFrom",
        "dateTo",
        "dateBasis",
        "sortBy",
        "sortDescending"
    ];

    /// <summary>
    /// Every camelCase query-string name GeoPropertySearchRequestDto binds from SearchNearby's
    /// [FromQuery] parameter. Same contract as <see cref="PublicPropertyListVaryByQueryParams"/>:
    /// SetVaryByQuery ignores any parameter missing from this list, so two requests differing only
    /// in an omitted one would be served each other's cached response.
    /// OutputCacheVaryByQueryTests reflects over GeoPropertySearchRequestDto to keep the two in sync.
    /// </summary>
    public static readonly string[] PublicPropertyGeoSearchVaryByQueryParams =
    [
        "latitude",
        "longitude",
        "radiusKm",
        "page",
        "pageSize",
        "countryCode",
        "city",
        "region",
        "listingType",
        "status",
        "condition",
        "minPrice",
        "maxPrice",
        "currencyCode",
        "minRooms",
        "maxRooms",
        "minArea",
        "maxArea",
        "floorFrom",
        "floorTo",
        "hasBalcony",
        "hasElevator",
        "hasParkingSpace",
        "ownerId",
        "agencyId",
        "searchTerm",
        "placeText",
        "propertyTypeId",
        "governorateId",
        "districtId",
        "neighborhoodId",
        "locationId",
        "amenityIds",
        "datePreset",
        "dateFrom",
        "dateTo",
        "dateBasis"
    ];

    /// <summary>
    /// The query keys that change the answer of GET /api/properties/floors: the list's filters without paging, ordering,
    /// the interest ranking and the floor filter itself (it is what is being chosen, so it never narrows its own
    /// options). Derived from the list's keys so a new list filter is part of this key too.
    /// </summary>
    public static readonly string[] PublicPropertyFloorsVaryByQueryParams = PublicPropertyListVaryByQueryParams
        .Except(["page", "pageSize", "sortBy", "sortDescending", "interestGovernorateIds", "floorFrom", "floorTo", "floorMode"])
        .ToArray();

    public static IServiceCollection AddScaleOutOutputCaching(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        // Launch audit A6-002: the public list/details/geo responses are cached in the API
        // process's memory by default. On Redis every public GET cost Redis commands (a read, and
        // a write plus a tag on a miss), which exhausts the Upstash free command quota. With one
        // API instance (Render free) the memory store is exact: property writes evict it in the
        // same process. With several instances, set OutputCache:Store=Redis so a write on one
        // instance also evicts the others (otherwise they serve the old response until the
        // 30-60 s TTL ends).
        var store = configuration["OutputCache:Store"];
        var useRedis = string.Equals(store, "Redis", StringComparison.OrdinalIgnoreCase);

        if (!useRedis)
        {
            if (!string.IsNullOrWhiteSpace(store) &&
                !string.Equals(store, "Memory", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"OutputCache:Store must be 'Memory' or 'Redis', not '{store}'.");
            }

            services.AddOutputCache(ConfigurePolicies);
            return services;
        }

        var redisConnection =
            configuration.GetConnectionString("Redis") ??
            configuration["Redis:ConnectionString"];

        if (string.IsNullOrWhiteSpace(redisConnection))
        {
            throw new InvalidOperationException(
                "OutputCache:Store=Redis needs a Redis connection string.");
        }

        services.AddStackExchangeRedisOutputCache(options =>
        {
            options.ConfigurationOptions = BuildCacheRedisOptions(redisConnection);
            options.InstanceName =
                $"HudhudNestApi:{environment.EnvironmentName}:v1:OutputCache:";
        });

        services.AddOutputCache(ConfigurePolicies);

        // Fail open: a stopped Redis must cost the request nothing (see ResilientOutputCacheStore).
        WrapStoreWithCircuitBreaker(services);

        return services;
    }

    /// <summary>
    /// The cache connection, tuned to give up quickly. The general-purpose timeouts (5 s) are right for rate limiting,
    /// which must not guess, but a cache miss is cheap: with Redis stopped they made every cached read wait about 11.5 s.
    /// FailFast makes commands fail at once while the connection is down instead of queueing until the timeout.
    /// </summary>
    internal static StackExchange.Redis.ConfigurationOptions BuildCacheRedisOptions(string connectionString)
    {
        var options = HudhudNestApi.Security.RateLimiting.RedisConfigurationOptionsFactory.Build(connectionString);
        options.AbortOnConnectFail = false;
        options.ConnectRetry = 1;
        options.ConnectTimeout = 1000;
        options.SyncTimeout = 500;
        options.AsyncTimeout = 500;
        options.BacklogPolicy = StackExchange.Redis.BacklogPolicy.FailFast;
        return options;
    }

    private static void WrapStoreWithCircuitBreaker(IServiceCollection services)
    {
        var registered = services.LastOrDefault(d => d.ServiceType == typeof(IOutputCacheStore))
            ?? throw new InvalidOperationException("The Redis output cache store was not registered.");
        services.Remove(registered);

        // Resolve the original registration by its own shape, then decorate it.
        services.AddSingleton<IOutputCacheStore>(provider =>
        {
            IOutputCacheStore inner = registered switch
            {
                { ImplementationInstance: IOutputCacheStore instance } => instance,
                { ImplementationFactory: { } factory } => (IOutputCacheStore)factory(provider),
                { ImplementationType: { } type } => (IOutputCacheStore)ActivatorUtilities.CreateInstance(provider, type),
                _ => throw new InvalidOperationException("Unsupported output cache store registration.")
            };

            return new ResilientOutputCacheStore(
                inner,
                provider.GetRequiredService<ILogger<ResilientOutputCacheStore>>(),
                provider.GetService<TimeProvider>());
        });
    }

    private static void ConfigurePolicies(
        OutputCacheOptions options)
    {
        options.DefaultExpirationTimeSpan =
            TimeSpan.FromSeconds(30);

        options.MaximumBodySize =
            2 * 1024 * 1024;

        options.SizeLimit =
            128 * 1024 * 1024;

        options.AddPolicy(
            MarketInsightsPolicy,
            policy => policy
                .Expire(TimeSpan.FromMinutes(5))
                .SetVaryByQuery("countryCode")
                .Tag(AnalyticsTag));

        // Area price statistics are rebuilt every few hours, so a short cache is safe. Every
        // query key is part of the cache key: one estimate must never be served for another.
        options.AddPolicy(
            PriceEstimatesPolicy,
            policy => policy
                .Expire(TimeSpan.FromMinutes(10))
                .SetVaryByQuery("kind", "governorateId", "districtId", "propertyTypeId", "area", "currency")
                .Tag(AnalyticsTag));

        options.AddPolicy(
            PublicPropertyListPolicy,
            policy => policy
                .Expire(PublicPropertyListMaxAge)
                .SetVaryByQuery(PublicPropertyListVaryByQueryParams)
                .Tag(OutputCacheTags.Properties));

        // Same TTL and the same "properties" tag as the list, so every property write that
        // evicts the list also evicts this. The key is the exact query string (coordinates
        // included), so only byte-identical requests share an entry.
        options.AddPolicy(
            PublicPropertyFloorsPolicy,
            policy => policy
                .Expire(PublicPropertyListMaxAge)
                .SetVaryByQuery(PublicPropertyFloorsVaryByQueryParams)
                .Tag(OutputCacheTags.Properties));

        options.AddPolicy(
            PublicPropertyGeoSearchPolicy,
            policy => policy
                .Expire(PublicPropertyListMaxAge)
                .SetVaryByQuery(PublicPropertyGeoSearchVaryByQueryParams)
                .Tag(OutputCacheTags.Properties));

        // Growth engine P8: map boxes. Same TTL and tag as the list; every query key is part of the key.
        options.AddPolicy(
            PublicPropertyMapPolicy,
            policy => policy
                .Expire(PublicPropertyListMaxAge)
                .SetVaryByQuery("minLat", "minLng", "maxLat", "maxLng", "zoom", "listingType", "propertyTypeId", "minRooms")
                .Tag(OutputCacheTags.Properties));

        options.AddPolicy(
            PublicPropertyDetailsPolicy,
            policy => policy
                .Expire(PublicPropertyDetailsMaxAge)
                .Tag(OutputCacheTags.Properties));
    }
}