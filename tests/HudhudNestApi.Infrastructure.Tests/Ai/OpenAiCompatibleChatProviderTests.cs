using System.Net;
using System.Text;
using System.Text.Json;
using HudhudNestApi.Application.Ai.Intent;
using HudhudNestApi.Application.Ai.Models;
using HudhudNestApi.Infrastructure.Ai;

namespace HudhudNestApi.Infrastructure.Tests.Ai;

public sealed class OpenAiCompatibleChatProviderTests
{
    private const string Key = "test-model-key-123";

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string? Body)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (Seen) Seen.Add((request, body));
            cancellationToken.ThrowIfCancellationRequested();
            return await respond(request);
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
    }

    private static ChatModelOptions Options(string baseUrl = "https://ai.example.org", string? key = Key) => new()
    {
        BaseUrl = baseUrl,
        ApiKey = key,
        ModelName = "qwen-test",
        TimeoutSeconds = 2,
        MaxConcurrency = 1,
        QueueWaitSeconds = 0
    };

    private static HttpResponseMessage Completion(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            JsonSerializer.Serialize(new
            {
                choices = new[] { new { message = new { role = "assistant", content } } },
                usage = new { prompt_tokens = 120, completion_tokens = 30 }
            }),
            Encoding.UTF8,
            "application/json")
    };

    private static ChatRequest Request() => new(
        [new ChatMessage("system", ModelIntent.SystemPrompt), new ChatMessage("user", "شقة في دمشق")],
        300,
        ModelIntent.JsonSchema);

    private static async Task<OpenAiCompatibleChatProvider> HealthyProvider(StubHandler handler, ChatModelOptions? options = null)
    {
        var provider = new OpenAiCompatibleChatProvider(new Factory(handler), options ?? Options());
        Assert.True(await provider.CheckHealthAsync(default));
        return provider;
    }

    [Fact]
    public async Task Sends_a_schema_constrained_request_with_the_bearer_key_and_reads_the_answer()
    {
        var handler = new StubHandler(r => Task.FromResult(r.RequestUri!.AbsolutePath == "/health"
            ? new HttpResponseMessage(HttpStatusCode.OK)
            : Completion("{\"kind\":\"search\"}")));
        using var provider = await HealthyProvider(handler);

        var result = await provider.CompleteAsync(Request(), default);

        Assert.Null(result.Failure);
        Assert.Equal("{\"kind\":\"search\"}", result.Text);
        Assert.Equal(120, result.Usage!.InputTokens);
        Assert.Equal(30, result.Usage.OutputTokens);

        var (request, body) = handler.Seen.Last();
        Assert.Equal("https://ai.example.org/v1/chat/completions", request.RequestUri!.ToString());
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal(Key, request.Headers.Authorization.Parameter);

        using var json = JsonDocument.Parse(body!);
        var root = json.RootElement;
        Assert.Equal(0, root.GetProperty("temperature").GetInt32());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.Equal("json_schema", root.GetProperty("response_format").GetProperty("type").GetString());
        Assert.Equal(21, root.GetProperty("response_format").GetProperty("json_schema").GetProperty("schema").GetProperty("required").GetArrayLength());
        Assert.Equal(2, root.GetProperty("messages").GetArrayLength());
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, ChatFailureKind.Overloaded)]
    [InlineData(HttpStatusCode.ServiceUnavailable, ChatFailureKind.Overloaded)]
    [InlineData(HttpStatusCode.GatewayTimeout, ChatFailureKind.Timeout)]
    [InlineData(HttpStatusCode.InternalServerError, ChatFailureKind.Transient)]
    [InlineData(HttpStatusCode.BadRequest, ChatFailureKind.Permanent)]
    [InlineData(HttpStatusCode.Unauthorized, ChatFailureKind.Permanent)]
    public async Task Http_failures_map_to_failure_kinds(HttpStatusCode status, ChatFailureKind expected)
    {
        var handler = new StubHandler(r => Task.FromResult(new HttpResponseMessage(r.RequestUri!.AbsolutePath == "/health" ? HttpStatusCode.OK : status)));
        using var provider = await HealthyProvider(handler);
        Assert.Equal(expected, (await provider.CompleteAsync(Request(), default)).Failure);
    }

    [Fact]
    public async Task Network_error_is_transient_and_slow_host_times_out()
    {
        var network = new StubHandler(r => r.RequestUri!.AbsolutePath == "/health"
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))
            : throw new HttpRequestException("connection refused"));
        using (var provider = await HealthyProvider(network))
            Assert.Equal(ChatFailureKind.Transient, (await provider.CompleteAsync(Request(), default)).Failure);

        var slow = new StubHandler(async r =>
        {
            if (r.RequestUri!.AbsolutePath != "/health") await Task.Delay(TimeSpan.FromSeconds(10));
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using (var provider = await HealthyProvider(slow))
            Assert.Equal(ChatFailureKind.Timeout, (await provider.CompleteAsync(Request(), default)).Failure);
    }

    [Fact]
    public async Task A_full_queue_answers_overloaded_instead_of_waiting()
    {
        var release = new TaskCompletionSource();
        var handler = new StubHandler(async r =>
        {
            if (r.RequestUri!.AbsolutePath != "/health") await release.Task;
            return r.RequestUri!.AbsolutePath == "/health" ? new HttpResponseMessage(HttpStatusCode.OK) : Completion("{}");
        });
        using var provider = await HealthyProvider(handler);

        var first = provider.CompleteAsync(Request(), default);
        var second = await provider.CompleteAsync(Request(), default);
        Assert.Equal(ChatFailureKind.Overloaded, second.Failure);

        release.SetResult();
        Assert.Null((await first).Failure);
    }

    [Fact]
    public async Task Is_available_only_after_a_good_health_check()
    {
        var healthy = true;
        var handler = new StubHandler(_ => Task.FromResult(new HttpResponseMessage(healthy ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable)));
        using var provider = new OpenAiCompatibleChatProvider(new Factory(handler), Options());

        Assert.False(provider.IsAvailable);
        await provider.CheckHealthAsync(default);
        Assert.True(provider.IsAvailable);
        healthy = false;
        await provider.CheckHealthAsync(default);
        Assert.False(provider.IsAvailable);
    }

    [Theory]
    [InlineData("https://api.openai.com")]
    [InlineData("https://api.anthropic.com/v1")]
    [InlineData("https://generativelanguage.googleapis.com")]
    [InlineData("https://api.mistral.ai")]
    [InlineData("https://openrouter.ai/api")]
    [InlineData("https://my-resource.openai.azure.com")]
    [InlineData("https://api-inference.huggingface.co")]
    public async Task Hosted_ai_services_are_refused_and_never_called(string baseUrl)
    {
        var handler = new StubHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        using var provider = new OpenAiCompatibleChatProvider(new Factory(handler), Options(baseUrl));

        Assert.NotNull(provider.ConfigurationError);
        Assert.False(await provider.CheckHealthAsync(default));
        Assert.Equal(ChatFailureKind.Disabled, (await provider.CompleteAsync(Request(), default)).Failure);
        Assert.Empty(handler.Seen);
    }

    [Theory]
    [InlineData("http://ai.example.org", Key, "https")]          // plain http to another machine
    [InlineData("https://ai.example.org", null, "ApiKey")]       // remote host without a key
    [InlineData("https://user:pw@ai.example.org", Key, "credentials")]
    [InlineData("", Key, "missing")]
    public void Unsafe_settings_are_refused(string baseUrl, string? key, string reason)
        => Assert.Contains(reason, Options(baseUrl, key).Validate()!, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void A_model_on_the_same_machine_may_use_plain_http_without_a_key()
        => Assert.Null(Options("http://127.0.0.1:8080", null).Validate());

    [Fact]
    public void The_key_never_appears_in_a_configuration_error()
    {
        var error = Options("http://ai.example.org", Key).Validate();
        Assert.DoesNotContain(Key, error!, StringComparison.Ordinal);
    }
}
