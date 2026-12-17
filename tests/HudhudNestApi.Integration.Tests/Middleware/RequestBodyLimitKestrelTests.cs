using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using HudhudNestApi.Controllers;
using HudhudNestApi.Middleware;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HudhudNestApi.Integration.Tests.Middleware;

/// <summary>
/// Audit 2026-12-17: a JSON body over an endpoint's [RequestSizeLimit] made Kestrel throw
/// BadHttpRequestException (413) while the body was bound, and the API answered 500 and logged an ERROR.
///
/// These tests start a REAL Kestrel server on a loopback port. WebApplicationFactory's TestServer does not
/// enforce request-size limits, which is why the older tests (they accept 400 or 413) never saw the bug.
/// The limits come from the real controllers' constants, and a guard test checks the real actions still carry them.
/// The server uses the real ExceptionHandlingMiddleware in the Production environment; no database, no network
/// beyond 127.0.0.1.
/// </summary>
public sealed class RequestBodyLimitKestrelTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private readonly CapturingLoggerProvider _logs = new();

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Listen(IPAddress.Loopback, 0, listen => listen.Protocols = HttpProtocols.Http1);
        });
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(_logs);
        builder.Services
            .AddControllers()
            .ConfigureApplicationPartManager(manager =>
            {
                manager.FeatureProviders.Clear();
                manager.FeatureProviders.Add(new OnlyBodyLimitControllers());
                manager.ApplicationParts.Add(new AssemblyPart(typeof(RequestBodyLimitKestrelTests).Assembly));
            });

        _app = builder.Build();
        _app.UseMiddleware<ExceptionHandlingMiddleware>();
        _app.MapControllers();
        await _app.StartAsync();

        var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _client = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(30) };
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private sealed class OnlyBodyLimitControllers : ControllerFeatureProvider
    {
        protected override bool IsController(TypeInfo typeInfo) => typeInfo.AsType() == typeof(BodyLimitController);
    }

    public sealed class Payload
    {
        public string? Text { get; set; }
    }

    [ApiController]
    [Route("limit")]
    public sealed class BodyLimitController : ControllerBase
    {
        [HttpPost("leads")]
        [RequestSizeLimit(PublicLeadsController.MaxBodyBytes)]
        public IActionResult Leads([FromBody] Payload? body) => Ok(new { length = body?.Text?.Length ?? 0 });

        [HttpPost("track")]
        [RequestSizeLimit(PublicLeadsController.MaxTrackBodyBytes)]
        public IActionResult Track([FromBody] Payload? body) => Ok(new { length = body?.Text?.Length ?? 0 });

        [HttpPost("telemetry")]
        [RequestSizeLimit(ClientTelemetryController.MaxBodyBytes)]
        public IActionResult Telemetry([FromBody] Payload? body) => Ok(new { length = body?.Text?.Length ?? 0 });

        [HttpPost("upload")]
        [RequestSizeLimit(4 * 1024)]
        public IActionResult Upload(IFormFile file) => Ok(new { file.Length });

        [HttpPost("unlimited")]
        public IActionResult Normal([FromBody] Payload? body) => Ok(new { length = body?.Text?.Length ?? 0 });

        [HttpPost("bad")]
        public IActionResult Bad() => throw new Microsoft.AspNetCore.Http.BadHttpRequestException("Malformed request.", StatusCodes.Status400BadRequest);
    }

    public static IEnumerable<object[]> Limits()
    {
        yield return new object[] { "leads", PublicLeadsController.MaxBodyBytes };
        yield return new object[] { "track", PublicLeadsController.MaxTrackBodyBytes };
        yield return new object[] { "telemetry", (long)ClientTelemetryController.MaxBodyBytes };
    }

    private static StringContent Json(int textLength) =>
        new(JsonSerializer.Serialize(new Payload { Text = new string('a', textLength) }), Encoding.UTF8, "application/json");

    [Theory(DisplayName = "A JSON body inside the limit is accepted")]
    [MemberData(nameof(Limits))]
    [Trait("Category", "Integration")]
    public async Task BodyInsideLimit_IsAccepted(string route, long limit)
    {
        var response = await _client.PostAsync($"/limit/{route}", Json((int)limit - 200));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory(DisplayName = "A JSON body over the limit answers 413 with a stable code, never 500")]
    [MemberData(nameof(Limits))]
    [Trait("Category", "Integration")]
    public async Task BodyOverLimit_Is413(string route, long limit)
    {
        var response = await _client.PostAsync($"/limit/{route}", Json((int)limit + 1000));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        using var json = JsonDocument.Parse(body);
        Assert.Equal("PAYLOAD_TOO_LARGE", json.RootElement.GetProperty("code").GetString());
        Assert.DoesNotContain("Exception", body, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", body, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "An over-limit body sent chunked (no Content-Length) also answers 413")]
    [MemberData(nameof(Limits))]
    [Trait("Category", "Integration")]
    public async Task ChunkedBodyOverLimit_Is413(string route, long limit)
    {
        var bytes = Encoding.UTF8.GetBytes(await Json((int)limit + 1000).ReadAsStringAsync());
        using var content = new StreamContent(new ChunkedStream(bytes));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        var response = await _client.PostAsync($"/limit/{route}", content);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact(DisplayName = "An over-limit body is not logged as an unhandled exception and its content is never logged")]
    [Trait("Category", "Integration")]
    public async Task BodyOverLimit_IsNotLoggedAsError()
    {
        _logs.Clear();
        const string marker = "SECRET-LEAD-DETAILS-MARKER";
        var content = new StringContent(
            JsonSerializer.Serialize(new Payload { Text = marker + new string('a', (int)PublicLeadsController.MaxTrackBodyBytes) }),
            Encoding.UTF8, "application/json");

        var response = await _client.PostAsync("/limit/track", content);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.DoesNotContain(_logs.Entries, entry => entry.Level >= LogLevel.Error);
        Assert.DoesNotContain(_logs.Entries, entry => entry.Message.Contains("Unhandled exception", StringComparison.Ordinal));
        Assert.DoesNotContain(_logs.Entries, entry => entry.Message.Contains(marker, StringComparison.Ordinal));
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("Request body too large", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Ordinary requests on an endpoint with no limit are unaffected")]
    [Trait("Category", "Integration")]
    public async Task OrdinaryRequest_IsUnaffected()
    {
        var response = await _client.PostAsync("/limit/unlimited", Json(200_000));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact(DisplayName = "A multipart upload over its limit is still a client error and not a 500")]
    [Trait("Category", "Integration")]
    public async Task MultipartOverLimit_IsClientError()
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(new byte[64 * 1024]), "file", "big.bin");

        var response = await _client.PostAsync("/limit/upload", form);

        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge, $"got {(int)response.StatusCode}");
    }

    [Fact(DisplayName = "Another BadHttpRequestException keeps its own path and is not turned into 413")]
    [Trait("Category", "Integration")]
    public async Task OtherBadHttpRequest_IsNot413()
    {
        var response = await _client.PostAsync("/limit/bad", new StringContent("{}", Encoding.UTF8, "application/json"));

        Assert.NotEqual(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact(DisplayName = "The real endpoints still carry the limits these tests assume")]
    [Trait("Category", "Integration")]
    public void RealEndpoints_CarryTheExpectedLimits()
    {
        Assert.Equal(32 * 1024, PublicLeadsController.MaxBodyBytes);
        Assert.Equal(4 * 1024, PublicLeadsController.MaxTrackBodyBytes);
        Assert.Equal(16 * 1024, ClientTelemetryController.MaxBodyBytes);

        AssertLimit(typeof(PublicLeadsController), nameof(PublicLeadsController.Submit), PublicLeadsController.MaxBodyBytes);
        AssertLimit(typeof(PublicLeadsController), nameof(PublicLeadsController.Track), PublicLeadsController.MaxTrackBodyBytes);
        AssertLimit(typeof(PublicLeadsController), nameof(PublicLeadsController.TrackAction), PublicLeadsController.MaxTrackBodyBytes);
        AssertLimit(typeof(ClientTelemetryController), nameof(ClientTelemetryController.ReportErrors), ClientTelemetryController.MaxBodyBytes);
    }

    private static void AssertLimit(Type controller, string action, long expected)
    {
        var attribute = controller.GetMethod(action)!.GetCustomAttribute<RequestSizeLimitAttribute>();
        Assert.NotNull(attribute);
        Assert.Equal(expected, ((Microsoft.AspNetCore.Http.Metadata.IRequestSizeLimitMetadata)attribute!).MaxRequestBodySize);
    }

    /// <summary>A stream that reports no length, so HttpClient sends it chunked.</summary>
    private sealed class ChunkedStream(byte[] data) : Stream
    {
        private int _position;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = Math.Min(count, data.Length - _position);
            Array.Copy(data, _position, buffer, offset, read);
            _position += read;
            return read;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly List<(LogLevel Level, string Message)> _entries = [];

        public IReadOnlyList<(LogLevel Level, string Message)> Entries
        {
            get { lock (_entries) { return _entries.ToArray(); } }
        }

        public void Clear() { lock (_entries) { _entries.Clear(); } }
        public ILogger CreateLogger(string categoryName) => new Capture(this);
        public void Dispose() { }

        private sealed class Capture(CapturingLoggerProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var message = formatter(state, exception) + (exception is null ? "" : " | " + exception);
                lock (owner._entries) { owner._entries.Add((logLevel, message)); }
            }
        }
    }
}
