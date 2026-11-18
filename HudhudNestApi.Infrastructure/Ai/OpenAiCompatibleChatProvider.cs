using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using HudhudNestApi.Application.Ai.Models;

namespace HudhudNestApi.Infrastructure.Ai;

/// <summary>
/// Config section "HudhudAi:Model": the self-hosted model host (llama.cpp <c>llama-server</c>, or any server that
/// speaks the OpenAI chat-completions format). The key is a server secret (env var HudhudAi__Model__ApiKey); it is
/// never logged or returned.
/// </summary>
public sealed class ChatModelOptions
{
    public const string SectionName = "HudhudAi:Model";

    /// <summary>Base address of the model host, e.g. https://ai.example.org (https required unless loopback).</summary>
    public string? BaseUrl { get; set; }

    /// <summary>Bearer key the model host expects (llama-server --api-key). Empty only for a loopback host.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Model name sent in the request; llama-server ignores it, so it is a label for logs and metrics.</summary>
    public string ModelName { get; set; } = "local";

    /// <summary>Whole-request time limit including the wait for a slot.</summary>
    public int TimeoutSeconds { get; set; } = 20;

    /// <summary>Requests sent to the host at the same time (match llama-server --parallel).</summary>
    public int MaxConcurrency { get; set; } = 2;

    /// <summary>How long a request may wait for a free slot before it is answered by the rules instead.</summary>
    public int QueueWaitSeconds { get; set; } = 5;

    /// <summary>Seconds between health checks of the host (GET /health).</summary>
    public int HealthCheckSeconds { get; set; } = 30;

    /// <summary>
    /// Hosts of paid AI APIs. The provider refuses to start with any of them: the policy is a self-hosted model
    /// only, and no configuration mistake may send messages (or money) to an outside AI service.
    /// </summary>
    public static readonly IReadOnlyList<string> RefusedHosts =
    [
        "openai.com", "anthropic.com", "googleapis.com", "mistral.ai", "cohere.ai", "cohere.com", "groq.com",
        "together.xyz", "together.ai", "fireworks.ai", "deepseek.com", "openrouter.ai", "azure.com", "x.ai",
        "perplexity.ai", "replicate.com", "huggingface.co", "amazonaws.com", "deepinfra.com", "anyscale.com"
    ];

    /// <summary>Null when the settings are usable; otherwise why not (without the key or the full address).</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(BaseUrl) || !Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri))
            return "HudhudAi:Model:BaseUrl is missing or not an absolute address.";
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            return "HudhudAi:Model:BaseUrl must be http(s).";
        if (!string.IsNullOrEmpty(uri.UserInfo))
            return "HudhudAi:Model:BaseUrl must not contain credentials.";

        var host = uri.Host.ToLowerInvariant();
        if (RefusedHosts.Any(refused => host == refused || host.EndsWith("." + refused, StringComparison.Ordinal)))
            return "HudhudAi:Model:BaseUrl points to a hosted AI service; only a self-hosted model is allowed.";

        var loopback = uri.IsLoopback;
        if (!loopback && uri.Scheme != Uri.UriSchemeHttps)
            return "HudhudAi:Model:BaseUrl must use https unless the model runs on the same machine.";
        if (!loopback && string.IsNullOrWhiteSpace(ApiKey))
            return "HudhudAi:Model:ApiKey is required for a model host that is not on the same machine.";
        if (TimeoutSeconds is < 1 or > 120) return "HudhudAi:Model:TimeoutSeconds must be 1-120.";
        if (MaxConcurrency is < 1 or > 64) return "HudhudAi:Model:MaxConcurrency must be 1-64.";
        return null;
    }
}

/// <summary>
/// The one model provider: an OpenAI-compatible chat-completions endpoint on a self-hosted machine. Asks for a
/// JSON-schema-constrained answer, limits parallel requests with a small queue, maps HTTP outcomes to
/// <see cref="ChatFailureKind"/> (429/503 = overloaded, other 5xx and network = transient, other 4xx = permanent)
/// and never logs or stores message text, answers or the key. <see cref="IsAvailable"/> follows the last health check.
/// </summary>
public sealed class OpenAiCompatibleChatProvider : IChatModelProvider, IDisposable
{
    public const string HttpClientName = "HudhudAiModel";

    private readonly IHttpClientFactory _factory;
    private readonly ChatModelOptions _options;
    private readonly SemaphoreSlim _slots;
    private readonly string? _configurationError;
    private volatile bool _healthy;

    public OpenAiCompatibleChatProvider(IHttpClientFactory factory, ChatModelOptions options)
    {
        _factory = factory;
        _options = options;
        _configurationError = options.Validate();
        _slots = new SemaphoreSlim(Math.Clamp(options.MaxConcurrency, 1, 64));
    }

    public string Name => "local";

    /// <summary>Why the provider will never be used (shown once at start-up), or null.</summary>
    public string? ConfigurationError => _configurationError;

    public bool IsAvailable => _configurationError is null && _healthy;

    /// <summary>Asks the host for GET /health; llama-server answers 200 once the model is loaded.</summary>
    public async Task<bool> CheckHealthAsync(CancellationToken ct)
    {
        if (_configurationError is not null)
        {
            _healthy = false;
            return false;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            using var request = new HttpRequestMessage(HttpMethod.Get, Endpoint("health"));
            Authorize(request);
            using var response = await _factory.CreateClient(HttpClientName).SendAsync(request, timeout.Token);
            _healthy = response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            if (ct.IsCancellationRequested) throw;
            _healthy = false;
        }

        return _healthy;
    }

    public async Task<ChatResult> CompleteAsync(ChatRequest request, CancellationToken ct)
    {
        if (_configurationError is not null) return ChatResult.Fail(ChatFailureKind.Disabled);

        var started = Stopwatch.GetTimestamp();
        if (!await _slots.WaitAsync(TimeSpan.FromSeconds(Math.Max(0, _options.QueueWaitSeconds)), ct))
            return ChatResult.Fail(ChatFailureKind.Overloaded);

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 1, 120)));

            using var message = new HttpRequestMessage(HttpMethod.Post, Endpoint("v1/chat/completions"))
            {
                Content = JsonContent.Create(BuildBody(request), options: Json)
            };
            Authorize(message);

            using var response = await _factory.CreateClient(HttpClientName).SendAsync(message, timeout.Token);
            if (!response.IsSuccessStatusCode)
                return ChatResult.Fail(Classify(response.StatusCode));

            var body = await response.Content.ReadFromJsonAsync<CompletionResponse>(Json, timeout.Token);
            var text = body?.Choices is { Count: > 0 } choices ? choices[0].Message?.Content : null;
            if (string.IsNullOrWhiteSpace(text)) return ChatResult.Fail(ChatFailureKind.Permanent);

            var usage = new ChatUsage(
                body!.Usage?.PromptTokens ?? 0,
                body.Usage?.CompletionTokens ?? 0,
                Stopwatch.GetElapsedTime(started),
                _options.ModelName);
            return new ChatResult(text, usage, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return ChatResult.Fail(ChatFailureKind.Timeout);
        }
        catch (HttpRequestException)
        {
            return ChatResult.Fail(ChatFailureKind.Transient);
        }
        catch (JsonException)
        {
            return ChatResult.Fail(ChatFailureKind.Permanent);
        }
        finally
        {
            _slots.Release();
        }
    }

    public static ChatFailureKind Classify(HttpStatusCode status) => status switch
    {
        HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable => ChatFailureKind.Overloaded,
        HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => ChatFailureKind.Timeout,
        >= HttpStatusCode.InternalServerError => ChatFailureKind.Transient,
        _ => ChatFailureKind.Permanent
    };

    private object BuildBody(ChatRequest request)
    {
        var body = new Dictionary<string, object?>
        {
            ["model"] = _options.ModelName,
            ["messages"] = request.Messages.Select(m => new { role = m.Role, content = m.Content }).ToArray(),
            ["max_tokens"] = request.MaxOutputTokens,
            ["temperature"] = 0,
            ["stream"] = false
        };

        if (request.JsonSchema is { } schema)
        {
            using var document = JsonDocument.Parse(schema);
            body["response_format"] = new
            {
                type = "json_schema",
                json_schema = new { name = "hudhud_intent", strict = true, schema = document.RootElement.Clone() }
            };
        }

        return body;
    }

    private Uri Endpoint(string path) => new(new Uri(_options.BaseUrl!.TrimEnd('/') + "/"), path);

    private void Authorize(HttpRequestMessage request)
    {
        if (!string.IsNullOrWhiteSpace(_options.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
    }

    public void Dispose() => _slots.Dispose();

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private sealed record CompletionResponse(IReadOnlyList<Choice>? Choices, CompletionUsage? Usage);

    private sealed record Choice(ChoiceMessage? Message);

    private sealed record ChoiceMessage(string? Content);

    private sealed record CompletionUsage(
        [property: JsonPropertyName("prompt_tokens")] int PromptTokens,
        [property: JsonPropertyName("completion_tokens")] int CompletionTokens);
}
