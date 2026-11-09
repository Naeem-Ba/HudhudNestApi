using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Infrastructure.Locations;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Valuation.Interfaces;

namespace HudhudNestApi.Infrastructure.Lookups;

internal static class LookupInfrastructureRegistration
{
    public static IServiceCollection AddLookupInfrastructure(
        this IServiceCollection services)
    {
        services.AddScoped<ICommonLookupService, CommonLookupService>();
        services.AddScoped<ILocationHierarchyChecker, LocationHierarchyChecker>();
        services.AddScoped<ILocationSuggestionService, LocationSuggestionService>();

        // Stage 4 (Valuation Office Matching) Level 4 fallback — see
        // IGovernorateNeighborProvider's doc comment for why this lives here.
        services.AddScoped<IGovernorateNeighborProvider, GovernorateNeighborProvider>();

        // Location catalog: hierarchy, hybrid map lookups, proposals and administration.
        services.AddScoped<LocationCatalog>();
        services.AddScoped<HudhudNestApi.Application.Locations.ILocationCatalog>(sp => sp.GetRequiredService<HudhudNestApi.Infrastructure.Locations.LocationCatalog>());
        services.AddScoped<HudhudNestApi.Application.Locations.ILocationResolver>(sp => sp.GetRequiredService<HudhudNestApi.Infrastructure.Locations.LocationCatalog>());
        services.AddScoped<HudhudNestApi.Application.Locations.ILocationEngine, HudhudNestApi.Infrastructure.Locations.LocationEngine>();
        services.AddScoped<HudhudNestApi.Application.Locations.ILocationRequestService, HudhudNestApi.Infrastructure.Locations.LocationRequestService>();
        services.AddScoped<HudhudNestApi.Application.Locations.ILocationAdminService, HudhudNestApi.Infrastructure.Locations.LocationAdminService>();
        services.AddScoped<HudhudNestApi.Application.Locations.ILocationLegacySync, HudhudNestApi.Infrastructure.Locations.LocationLegacySync>();
        services.AddScoped<HudhudNestApi.Application.Locations.IListingLocationApplier, HudhudNestApi.Infrastructure.Locations.ListingLocationApplier>();
        services.AddSingleton<HudhudNestApi.Infrastructure.Locations.LocationProofProtector>();
        services.AddSingleton<HudhudNestApi.Infrastructure.Locations.GeocodingThrottle>();
        services.AddSingleton<HudhudNestApi.Infrastructure.Locations.GeocodingCircuitBreaker>();
        services.AddOptions<HudhudNestApi.Infrastructure.Locations.GeocodingOptions>().BindConfiguration(HudhudNestApi.Infrastructure.Locations.GeocodingOptions.SectionName);
        services.AddHttpClient<HudhudNestApi.Application.Locations.IGeocodingProvider, HudhudNestApi.Infrastructure.Locations.NominatimGeocodingProvider>(
            (sp, client) =>
            {
                var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<HudhudNestApi.Infrastructure.Locations.GeocodingOptions>>().Value;
                client.BaseAddress = new Uri(options.BaseUrl.TrimEnd('/') + "/");
                client.Timeout = TimeSpan.FromSeconds(Math.Max(2, options.TimeoutSeconds + 2));
                var contact = string.IsNullOrWhiteSpace(options.ContactEmail) ? "contact-not-configured" : options.ContactEmail;
                client.DefaultRequestHeaders.UserAgent.ParseAdd($"HudhudNest/1.0 (+{contact})");
            });

        return services;
    }
}
