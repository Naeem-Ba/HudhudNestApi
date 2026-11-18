using System.Diagnostics;
using HudhudNestApi.Application.Ai.Models;
using HudhudNestApi.Application.Common.Observability;
using Microsoft.Extensions.Options;

namespace HudhudNestApi.Application.Ai.Intent;

/// <summary>Where an understanding came from (a metric label; never message content).</summary>
public enum AiIntentSource
{
    Rules = 1,
    Model = 2,

    /// <summary>The model was asked but failed or answered outside the schema; the rules answered instead.</summary>
    RulesAfterModelFailure = 3
}

public sealed record AiResolvedIntent(AiIntent Intent, AiIntentSource Source);

/// <summary>
/// Understands one message: the rule-based extractor always runs (instant, free); the self-hosted model is asked
/// only when <see cref="HudhudAiOptions.ModelMode"/> says so and the model host is healthy. Whatever the model
/// returns passes <see cref="ModelIntent.Parse"/>; on any failure the rules' answer is used, so a model outage never
/// breaks the assistant and never reaches a paid service.
/// </summary>
public sealed class AiIntentResolver
{
    private readonly IIntentExtractor _rules;
    private readonly IChatModelProvider _model;
    private readonly IOptionsMonitor<HudhudAiOptions> _options;

    public AiIntentResolver(IIntentExtractor rules, IChatModelProvider model, IOptionsMonitor<HudhudAiOptions> options)
    {
        _rules = rules;
        _model = model;
        _options = options;
    }

    public const int MaxOutputTokens = 300;

    public async Task<AiResolvedIntent> ResolveAsync(string message, CancellationToken ct)
    {
        var fromRules = _rules.Extract(message);
        var mode = _options.CurrentValue.ModelMode;

        var askModel = _model.IsAvailable && mode switch
        {
            AiModelModes.Primary => true,
            AiModelModes.WhenUnclear => fromRules.Kind == AiIntentKind.Unclear,
            _ => false
        };

        if (!askModel)
        {
            ApplicationTelemetry.RecordAiIntentSource(AiIntentSource.Rules.ToString());
            return new AiResolvedIntent(fromRules, AiIntentSource.Rules);
        }

        var fromModel = await AskModelAsync(message, ct);
        if (fromModel is null)
        {
            ApplicationTelemetry.RecordAiIntentSource(AiIntentSource.RulesAfterModelFailure.ToString());
            return new AiResolvedIntent(fromRules, AiIntentSource.RulesAfterModelFailure);
        }

        ApplicationTelemetry.RecordAiIntentSource(AiIntentSource.Model.ToString());
        return new AiResolvedIntent(fromModel, AiIntentSource.Model);
    }

    /// <summary>Only the message itself is sent: no user id, no history, no listing or contact data.</summary>
    private async Task<AiIntent?> AskModelAsync(string message, CancellationToken ct)
    {
        var request = new ChatRequest(
            [new ChatMessage("system", ModelIntent.SystemPrompt), new ChatMessage("user", ModelIntent.BuildUserContent(message))],
            MaxOutputTokens,
            ModelIntent.JsonSchema);

        var started = Stopwatch.GetTimestamp();
        ChatResult result;
        try
        {
            result = await _model.CompleteAsync(request, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            result = ChatResult.Fail(ChatFailureKind.Timeout);
        }

        if (result.Failure is { } failure)
        {
            ApplicationTelemetry.RecordAiModelCall(failure.ToString(), Stopwatch.GetElapsedTime(started).TotalMilliseconds, null);
            return null;
        }

        var parsed = ModelIntent.Parse(result.Text, message);
        ApplicationTelemetry.RecordAiModelCall(parsed is null ? "InvalidOutput" : "Ok", Stopwatch.GetElapsedTime(started).TotalMilliseconds, result.Usage);
        return parsed;
    }
}
