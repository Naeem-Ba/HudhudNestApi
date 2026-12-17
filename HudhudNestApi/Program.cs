using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.Configuration;
using StackExchange.Redis;
using HudhudNestApi.Application;
using HudhudNestApi.Infrastructure;
using HudhudNestApi.Infrastructure.Hubs;
using HudhudNestApi.Middleware;
using HudhudNestApi.Observability;
using HudhudNestApi.Security.Csrf;
using HudhudNestApi.Security.Headers;
using HudhudNestApi.Security.RateLimiting;
using HudhudNestApi.Performance;
using HudhudNestApi.Configuration;
using HudhudNestApi.Health;

var builder = WebApplication.CreateBuilder(args);

// QA phase 17, P17-D09: do not announce the web server in a "Server: Kestrel" header.
builder.WebHost.ConfigureKestrel(kestrel => kestrel.AddServerHeader = false);

builder.AddHudhudNestApiObservability();
StagingEnvironmentGuard.Validate(builder.Configuration, builder.Environment);
ProductionEnvironmentGuard.Validate(builder.Configuration, builder.Environment);
TestEnvironmentGuard.Validate(builder.Environment);

builder.Services.AddTrustedForwardedHeaders(
    builder.Configuration,
    builder.Environment);

var isTestingOrCi =
    builder.Environment.EnvironmentName.Equals("Testing", StringComparison.OrdinalIgnoreCase) ||
    builder.Environment.EnvironmentName.Equals("CI", StringComparison.OrdinalIgnoreCase);

var (redisConnectionString, hasRedisConnectionString) = RedisConnectionResolver.ResolveAndConfigure(builder);

var redisRateLimitingEnabled =
    builder.Configuration.GetValue<bool?>("RateLimiting:Redis:Enabled")
    ?? builder.Configuration.GetValue<bool?>("RedisRateLimiting:Enabled")
    ?? builder.Environment.IsProduction();

var useRedisRateLimiting = redisRateLimitingEnabled && hasRedisConnectionString;

// General-purpose, always-available Redis connection -- independent of Redis rate limiting
// (RedisRateLimitingServiceCollectionExtensions.TryAddSingleton reuses this same
// registration when rate limiting is also enabled, rather than opening a second
// connection). Registered whenever a Redis connection string exists, in every environment,
// not just Production: OpenTelemetry's AddRedisInstrumentation() call below only produces
// Redis spans for IConnectionMultiplexer instances it can discover via DI, and
// ObservabilitySyntheticController's dependency check needs a real Redis ping it can trace.
if (hasRedisConnectionString)
{
    builder.Services.AddSingleton<IConnectionMultiplexer>(sp =>
    {
        var logger = sp.GetRequiredService<ILoggerFactory>().CreateLogger("Redis");
        var options = RedisConfigurationOptionsFactory.Build(redisConnectionString!);
        var multiplexer = ConnectionMultiplexer.Connect(options);

        logger.LogInformation(
            "Redis connection initialized. IsConnected={IsConnected}, Endpoints={Endpoints}",
            multiplexer.IsConnected,
            string.Join(",", multiplexer.GetEndPoints().Select(e => e.ToString())));

        return multiplexer;
    });
}

builder.Services.AddHsts(options =>
{
    options.MaxAge = TimeSpan.FromDays(365);
    options.IncludeSubDomains = true;
    options.Preload = true;
});

// -- 1. Culture ------------------------------------------------
AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;

// -- 2. Application Layer --------------------------------------
builder.Services.AddApplication();

// -- 3. Infrastructure Layer -----------------------------------
builder.Services.AddInfrastructure(
    builder.Configuration,
    builder.Environment);

if (builder.Environment.IsStaging() &&
    builder.Configuration.GetValue<bool>("Staging:TestSupport:Enabled"))
{
    builder.Services.AddHttpClient("ObservabilitySynthetic", client =>
    {
        var endpoint = builder.Configuration["Observability:Synthetic:HttpEndpoint"]
            ?? "http://synthetic-http:5678/";
        client.BaseAddress = new Uri(endpoint);
        client.Timeout = TimeSpan.FromSeconds(5);
    });
}

builder.Services.AddScaleOutOutputCaching(
    builder.Configuration,
    builder.Environment);

// Force the application cache to use the same Redis value resolved above.
// This prevents CachedSecurityStampValidator from using localhost:6379 in Production.
if (hasRedisConnectionString)
{
    builder.Services.AddStackExchangeRedisCache(options =>
    {
        options.Configuration = redisConnectionString;
        options.InstanceName = "HudhudNestApi:";
    });
}
else
{
    // Development/Testing fallback only. Production is guarded above.
    builder.Services.AddDistributedMemoryCache();
}

// Audit finding (2026-10): uncompressed JSON for GET /api/properties (many listings + image
// URL arrays per item) slows page load for both real users and crawlers, hurting Core Web
// Vitals/crawl budget. Production is likely already mitigated by Cloudflare's own edge
// compression in front of it, but Staging -- served directly off Render's edge, no CDN -- got
// none at all. EnableForHttps=true is safe here specifically because the one endpoint that
// returns a secret (CsrfController.GetCsrfToken) never also reflects attacker-controlled input
// in the same response, so the BREACH precondition (a secret compressed alongside
// attacker-influenced content, measured across many requests) does not apply to this API.
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Append("application/json");
});

builder.Services.AddHudhudNestApiSecurityHeaders(builder.Configuration);
builder.Services.AddHudhudNestApiAntiforgery(builder.Configuration, builder.Environment);

if (useRedisRateLimiting)
{
    builder.Services.AddHudhudNestApiRedisRateLimiting(
        builder.Configuration,
        builder.Environment);
}

// -- 4. JWT Authentication ---------------------------------------
builder.Services.AddHudhudNestApiJwtAuthentication(builder.Configuration, builder.Environment);

// -- 5. CORS -------------------------------------------------------
builder.Services.AddHudhudNestApiCors(builder.Configuration, builder.Environment, isTestingOrCi);

// -- 6. Controllers + JSON -------------------------------------
builder.Services.AddScoped<HudhudNestApi.Filters.AdminAuditFilter>();
builder.Services
    .AddControllers(options =>
        options.Conventions.Add(new HudhudNestApi.Security.RateLimiting.DefaultWriteRateLimitConvention()))
    .AddJsonOptions(options =>
    {
        // RELEASE-BLOCKERS-AR.md B-11: was `null` (PascalCase by default), forcing every
        // endpoint that needed camelCase — historically just /auth/login — to carry manual
        // [JsonPropertyName] attributes, while the Angular client ran a client-side
        // apiToCamelCase() adapter across ~15 other files to paper over the rest. One
        // consistent policy for the whole API removes both: LoginResponseDto's attributes
        // are now redundant (kept for clarity, not correctness) and the adapter is deleted.
        options.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        // Short-stay check-in/out and quiet hours arrive as "HH:mm" from <input type="time">;
        // the built-in TimeOnly converter rejects that (it requires seconds).
        options.JsonSerializerOptions.Converters.Add(new HudhudNestApi.Configuration.LenientTimeOnlyJsonConverter());
        options.JsonSerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
    });

// Output guard of the photo watermark delivery: a stored authenticated-photo reference never leaves the API as it is.
builder.Services.AddOptions<Microsoft.AspNetCore.Mvc.JsonOptions>()
    .Configure<HudhudNestApi.Application.Common.Interfaces.IImageDeliveryService>((options, images) =>
        options.JsonSerializerOptions.Converters.Add(new HudhudNestApi.Configuration.ManagedImageUrlJsonConverter(images)));

// -- 7. SignalR ------------------------------------------------
builder.Services.AddHudhudNestApiSignalR(
    builder.Configuration,
    builder.Environment,
    redisConnectionString,
    hasRedisConnectionString);

// -- 8. Swagger ------------------------------------------------
builder.Services.AddHudhudNestApiSwagger();

// -- 9. Rate Limiting ------------------------------------------
builder.Services.AddHudhudNestApiRateLimiting();

// Security audit 2026-12-05, B-01: admin TOTP step-up. Mode defaults to Off.
builder.Services.Configure<HudhudNestApi.Security.AdminMfa.AdminMfaOptions>(
    builder.Configuration.GetSection(HudhudNestApi.Security.AdminMfa.AdminMfaOptions.SectionName));

// -- 9b. Reference-data seeding (background in Production/Staging) --
builder.Services.AddReferenceDataSeeding(builder.Configuration, builder.Environment);

var app = builder.Build();

// QA Phase 21, P21-D02: warns when Production would export no telemetry (see the validator).
HudhudNestApi.Observability.HudhudNestApiObservabilityValidator.WarnWhenProductionExportsNothing(
    app.Environment.IsProduction(),
    app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<HudhudNestApi.Observability.HudhudNestApiObservabilityOptions>>().Value,
    app.Logger);

// useRedisRateLimiting above only decides what to register. Which limiter runs is decided from the
// built host's configuration, the same options the Redis middleware reads per request -- see
// IsRedisRateLimitingActive for how the two disagreeing left a host with no rate limiting at all.
var redisRateLimitingActive = app.Services.IsRedisRateLimitingActive();

// The IConnectionMultiplexer singleton is otherwise built lazily by whichever request needs it
// first, and with abortConnect=false ConnectionMultiplexer.Connect returns before the socket is
// up. On a freshly started instance the first rate-limited requests therefore hit
// IsConnected=false and were rejected with the limiter's intentional fail-closed 503
// ("Redis rate limiter is enabled but Redis is not connected"), while /health/ready already
// answered 200 -- seen as 10 unexpected 5xx in the rate-limit-login gate and, equally, a
// window of failed logins after every deploy. Connect eagerly before Kestrel starts listening
// and give the connection a bounded time to establish. If Redis is really down the instance
// still starts (fail-closed behaviour and readiness are unchanged).
if (redisRateLimitingActive)
{
    await RedisStartupConnection.EnsureConnectedAsync(
        app.Services.GetRequiredService<IConnectionMultiplexer>(),
        app.Configuration,
        app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Redis"));
}

// -- 10. Reference-data seeding ---------------------------------
// Inline only where background seeding is off (Development/Testing/CI). In Production/Staging the
// ReferenceDataSeedHostedService seeds after Kestrel is listening, so a slow database can no
// longer turn every restart into a 503 on /health/live.
await app.SeedReferenceDataAsync();

// -- 11. Middleware order --------------------------------------
if (app.Environment.IsProduction() &&
    !HudhudNestApi.Security.EdgeClientIpMiddleware.IsUsableSecret(app.Configuration["EdgeProxy:SharedSecret"]))
{
    // Not unsafe (without the secret the edge headers are ignored and stripped, so a client IP cannot be spoofed),
    // but every web auth request then carries the Netlify edge address: per-IP login/OTP/register limits become one
    // shared bucket for all web users. Surfaced here so an empty value in the live api.env is visible in the logs.
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup").LogWarning(
        "EdgeProxy:SharedSecret is missing or shorter than {Length} characters: the visitor IP sent by the Netlify auth proxy is not trusted and web auth rate limits share one bucket.",
        HudhudNestApi.Security.EdgeClientIpMiddleware.MinimumSecretLength);
}

app.UseForwardedHeaders();

// After ForwardedHeaders and before anything that reads the client IP (rate limiting, logging):
// trusts the visitor IP the Netlify auth proxy adds, only with the shared secret (audit A4-001).
app.UseMiddleware<HudhudNestApi.Security.EdgeClientIpMiddleware>();

if (app.Environment.IsProduction() || app.Environment.IsStaging())
{
    // Production incident (2026-09-18): Request.IsHttps is still false on every request here
    // even after ForwardedHeadersRegistration.cs's own RequireHeaderSymmetry=false fix (that
    // fix addressed a header-count-mismatch log/HSTS issue, not this) -- confirmed live via a
    // direct curl to https://wohnungen-api.onrender.com: cookies whose Secure attribute is
    // computed from Request.IsHttps (CookieSecurePolicy.SameAsRequest in CsrfExtensions.cs)
    // came back without it, and every browser drops a SameSite=None cookie missing Secure
    // outright. Render sits behind Cloudflare; whatever the true internal cause is (an
    // internal hop that isn't itself HTTPS, X-Forwarded-Proto not propagating as expected,
    // or something else), it isn't fixable from inside this app's ForwardedHeaders config --
    // confirmed by testing that config change already, live, twice.
    //
    // This sidesteps the unreliable detection instead of continuing to chase it: Production is
    // only ever reachable from the outside over real HTTPS (Cloudflare enforces this at its own
    // edge before any request reaches Render at all), so forcing the scheme here is not
    // pretending — it's asserting a fact that is already true for every real client, and letting
    // the rest of the pipeline (HSTS, CookieSecurePolicy.SameAsRequest, anything else that reads
    // Request.IsHttps) work correctly on that fact instead of on an unreliable internal signal.
    // Must run immediately after UseForwardedHeaders() so it wins over whatever that middleware
    // concluded, and before anything else in the pipeline reads Request.IsHttps.
    //
    // Extended to Staging (2026-09-18, same day, found live via a Playwright E2E run): Staging has the exact same structural cause,
    // arguably more reliably so -- its `propertyapi-staging-api.onrender.com` origin is served
    // directly off Render's own TLS-terminating edge (no custom domain/Cloudflare in front of
    // it the way Production has), and `ForwardedHeaders__Enabled=false` there (see
    // render-staging-deployment memory: no documented Render proxy CIDR was available to scope
    // KnownNetworks to) means Kestrel never learns the original request was HTTPS at all.
    // Confirmed live: a real login + forced-401 + silent-refresh E2E run against deployed
    // Staging got a 403 (CSRF validation failed) from POST /auth/refresh, because the
    // antiforgery cookie's Secure attribute -- computed from this same unreliable
    // Request.IsHttps -- was never set, so the browser dropped the SameSite=None cookie and no
    // real CSRF token ever reached the client to echo back.
    app.Use((context, next) =>
    {
        context.Request.Scheme = "https";
        return next();
    });
}

app.UsePerformanceInstanceHeader(app.Environment, app.Configuration);
app.UsePerformanceDatabaseDiagnostics(app.Environment, app.Configuration);
app.UseHudhudNestApiObservability();

if (app.Environment.IsProduction() || app.Environment.IsStaging())
{
    // Staging previously fell into the UseHttpsRedirection()-only branch below, so it never sent
    // Strict-Transport-Security at all -- easy to miss since AddHsts() above is already
    // unconditional, only the middleware that actually emits the header was Production-only.
    // Staging is reachable over the public internet (see the Request.Scheme comment above) with
    // no Cloudflare in front of it, unlike Production, so it benefits from HSTS at least as much.
    app.UseHsts();
}

if (!app.Environment.IsProduction())
{
    app.UseHttpsRedirection();
}

app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseHudhudNestApiSecurityHeaders();
// Must run before anything that writes the response body it should compress (Swagger's static
// JSON, static files, and every controller response below) -- see AddResponseCompression above.
app.UseResponseCompression();

var swaggerEnabled = app.Environment.IsDevelopment()
    || isTestingOrCi
    || (!app.Environment.IsProduction() && builder.Configuration.GetValue<bool>("Swagger:Enabled"));

if (swaggerEnabled)
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "HudhudNestApi v1");
        c.RoutePrefix = "swagger";
        c.DisplayRequestDuration();
    });
}

app.UseStaticFiles();

app.UseRouting();

app.UseCors("DefaultCors");

app.UseAuthentication();
app.UseMiddleware<HudhudNestApi.Security.PhoneVerificationRestrictionMiddleware>();

if (redisRateLimitingActive)
{
    app.UseRedisRateLimiting();
}
else
{
    app.UseRateLimiter();
}

app.UseCookieCsrfProtection();

app.UseAuthorization();
app.UseMiddleware<HudhudNestApi.Security.AdminMfa.AdminMfaEnforcementMiddleware>();

app.UseOutputCache();
// Bounds the DB/Redis probe behind the anonymous readiness endpoint -- see the middleware's remarks.
app.UseWhen(
    context => context.Request.Path.Equals("/health/ready", StringComparison.OrdinalIgnoreCase),
    branch => branch.UseMiddleware<ReadinessResponseCacheMiddleware>());
app.MapOperationalHealthEndpoints();
app.MapControllers();
// QA phase 17, P17-D08 (open): CloseOnAuthenticationExpiration is deliberately NOT enabled yet. The web client only
// reconnects after a connection LOSS, not after a clean server close, so closing at every 30-minute token expiry
// would silently stop live notifications until the page is reloaded. Enable it together with a client that refreshes
// the token and restarts the hub on close.
app.MapHub<NotificationHub>("/notificationHub");

app.Run();

public partial class Program
{
}
