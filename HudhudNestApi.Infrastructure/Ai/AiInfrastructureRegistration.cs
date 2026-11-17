using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Ai;
using HudhudNestApi.Application.Ai.Intent;
using HudhudNestApi.Application.Ai.Models;
using HudhudNestApi.Application.Ai.Search;

namespace HudhudNestApi.Infrastructure.Ai;

public static class AiInfrastructureRegistration
{
    public static IServiceCollection AddHudhudAi(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<HudhudAiOptions>().Bind(configuration.GetSection(HudhudAiOptions.SectionName));

        services.AddSingleton<IIntentExtractor, RuleBasedIntentExtractor>();
        services.AddScoped<AiSearchPlanner>();
        services.AddScoped<AiQuota>();
        services.AddScoped<IAiConversationRepository, AiConversationRepository>();
        services.AddScoped<IAiUsageStore, AiUsageStore>();
        services.AddScoped<IAiListingReader, AiListingReader>();

        // Stage 0 has no model. A self-hosted provider is added only after its own approval; never a paid API.
        services.AddSingleton<IChatModelProvider, NoChatModelProvider>();

        services.AddHostedService<AiRetentionHostedService>();
        return services;
    }
}
