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
        services.AddScoped<AiIntentResolver>();
        services.AddScoped<AiSearchPlanner>();
        services.AddScoped<AiQuota>();
        services.AddScoped<IAiConversationRepository, AiConversationRepository>();
        services.AddScoped<IAiUsageStore, AiUsageStore>();
        services.AddScoped<IAiListingReader, AiListingReader>();

        // One provider at most, and only a self-hosted one: "OpenAiCompatible" points at our own llama.cpp host.
        // Anything else (the default "None") means no model; paid hosted APIs are refused by ChatModelOptions.
        var providerName = configuration[$"{HudhudAiOptions.SectionName}:ModelProvider"];
        if (string.Equals(providerName, "OpenAiCompatible", StringComparison.OrdinalIgnoreCase))
        {
            var model = new ChatModelOptions();
            configuration.GetSection(ChatModelOptions.SectionName).Bind(model);
            services.AddSingleton(model);

            // Default HttpClient logging would print the host address of every request.
            services.AddHttpClient(OpenAiCompatibleChatProvider.HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
                .RemoveAllLoggers();
            services.AddSingleton<OpenAiCompatibleChatProvider>();
            services.AddSingleton<IChatModelProvider>(sp => sp.GetRequiredService<OpenAiCompatibleChatProvider>());
            services.AddHostedService<ChatModelHealthService>();
        }
        else
        {
            services.AddSingleton<IChatModelProvider, NoChatModelProvider>();
        }

        services.AddHostedService<AiRetentionHostedService>();
        return services;
    }
}
