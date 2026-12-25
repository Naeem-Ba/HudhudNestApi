using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Administration;

namespace HudhudNestApi.Infrastructure.Administration;

internal static class RegionalAdministrationRegistration
{
    public static IServiceCollection AddRegionalAdministration(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RegionalAdministrationOptions>(configuration.GetSection(RegionalAdministrationOptions.SectionName));
        services.AddHttpContextAccessor();

        services.AddScoped<IAdminScopeResolver, AdminScopeResolver>();
        services.AddScoped<IRegionalReader, RegionalReader>();
        services.AddScoped<IAdministrativeDecisionEngine, AdministrativeDecisionEngine>();
        services.AddScoped<AdministrativeAssignmentService>();
        services.AddScoped<IAdministrativeAssignmentService>(sp => sp.GetRequiredService<AdministrativeAssignmentService>());
        services.AddScoped<IAgencyStandingPolicy, AgencyStandingPolicy>();
        services.AddScoped<ConflictOfInterestChecker>();

        services.AddScoped<AdministrativeDecisionRecorder>();
        services.AddScoped<IAdministrativeDecisionRecorder>(sp => sp.GetRequiredService<AdministrativeDecisionRecorder>());
        services.AddScoped<AdministrativeRestrictionService>();
        services.AddScoped<IAdministrativeRestrictionService>(sp => sp.GetRequiredService<AdministrativeRestrictionService>());
        services.AddScoped<ModerationCaseService>();
        services.AddScoped<IModerationCaseService>(sp => sp.GetRequiredService<ModerationCaseService>());
        return services;
    }
}
