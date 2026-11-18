using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HudhudNestApi.Infrastructure.Ai;

/// <summary>
/// Checks the model host every <see cref="ChatModelOptions.HealthCheckSeconds"/> seconds. While it is down the
/// assistant keeps answering with the rules; a change of state is logged once (no address, no key).
/// </summary>
public sealed class ChatModelHealthService : BackgroundService
{
    private readonly OpenAiCompatibleChatProvider _provider;
    private readonly ChatModelOptions _options;
    private readonly ILogger<ChatModelHealthService> _logger;

    public ChatModelHealthService(OpenAiCompatibleChatProvider provider, ChatModelOptions options, ILogger<ChatModelHealthService> logger)
    {
        _provider = provider;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_provider.ConfigurationError is { } error)
        {
            _logger.LogWarning("Hudhud AI model is configured but will not be used: {Reason}", error);
            return;
        }

        bool? last = null;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Clamp(_options.HealthCheckSeconds, 5, 600)));
        do
        {
            var healthy = await _provider.CheckHealthAsync(stoppingToken);
            if (healthy != last)
            {
                if (healthy) _logger.LogInformation("Hudhud AI model host is healthy; model {Model} in use.", _options.ModelName);
                else _logger.LogWarning("Hudhud AI model host is not reachable; answering with the rule-based understanding.");
                last = healthy;
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
