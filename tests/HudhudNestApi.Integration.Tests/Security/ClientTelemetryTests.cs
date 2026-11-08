using System.Net;
using System.Net.Http.Json;
using HudhudNestApi.Controllers;
using HudhudNestApi.Integration.Tests.Investments;
using HudhudNestApi.Observability;

namespace HudhudNestApi.Integration.Tests.Security;

/// <summary>QA phase 21, D07: what the error-report endpoint keeps of an anonymous, attacker-controlled report.</summary>
public sealed class ClientTelemetryTests : IAsyncLifetime
{
    private readonly InvestmentApiTestFactory _factory = new();

    public Task InitializeAsync() => _factory.PrepareDatabaseAsync();

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    [Fact]
    public void Clean_ReplacesPersonalLookingText_AndKeepsTheRest()
    {
        var text = ClientErrorSanitizer.Clean(
            "Cannot save for ana@example.com phone +49 151 2345 6789 token eyJhbGciOi.eyJzdWIiOiIx.abc123 key AAAAAAAAAABBBBBBBBBBCCCCCCCCCCDDDD at https://hudhudnest.com/app/main.js?token=SECRET#x line 12",
            ClientErrorSanitizer.MaxMessageLength);

        Assert.DoesNotContain("ana@example.com", text);
        Assert.DoesNotContain("2345 6789", text);
        Assert.DoesNotContain("eyJ", text);
        Assert.DoesNotContain("AAAAAAAAAA", text);
        Assert.DoesNotContain("SECRET", text);
        Assert.DoesNotContain("hudhudnest.com", text);
        Assert.Contains("[email]", text);
        Assert.Contains("[number]", text);
        Assert.Contains("/app/main.js", text);
        Assert.Contains("line 12", text);
    }

    [Fact]
    public void Clean_ShortNumbersSurvive_ControlCharactersDoNot_AndLengthIsCut()
    {
        Assert.Equal("line 42 col 7", ClientErrorSanitizer.Clean("line 42 col 7", 100));
        var forged = ClientErrorSanitizer.Clean("first\nINFO forged\r\nline\0end", 100);
        Assert.DoesNotContain('\n', forged);
        Assert.DoesNotContain('\r', forged);
        Assert.DoesNotContain('\0', forged);
        Assert.InRange(ClientErrorSanitizer.Clean(string.Concat(Enumerable.Repeat("word ", 1000)), 50).Length, 49, 50);
        Assert.Equal("[token]", ClientErrorSanitizer.Clean(new string('a', 5000), 50));
        Assert.Equal(string.Empty, ClientErrorSanitizer.Clean("   ", 50));
        Assert.Equal(string.Empty, ClientErrorSanitizer.Clean(null, 50));
    }

    [Theory]
    [InlineData("https://hudhudnest.com/properties/123?x=1#y", "/properties/:id")]
    [InlineData("/properties/8e1c0c5e-1111-4a2b-9c3d-0123456789ab/edit", "/properties/:id/edit")]
    [InlineData("/auth/reset-password?token=abc", "/auth/reset-password")]
    [InlineData("/", "/")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void NormalizeRoute_DropsHostQueryAndIds(string? input, string expected)
        => Assert.Equal(expected, ClientErrorSanitizer.NormalizeRoute(input));

    [Fact]
    public void NormalizeRoute_IsBounded()
    {
        var route = ClientErrorSanitizer.NormalizeRoute("/" + string.Join('/', Enumerable.Repeat("segment", 100)));
        Assert.True(route.Length <= ClientErrorSanitizer.MaxRouteLength);
    }

    [Theory]
    [InlineData("WEB", "web")]
    [InlineData("android", "android")]
    [InlineData("ios", "ios")]
    [InlineData("windows-phone", "unknown")]
    [InlineData(null, "unknown")]
    public void Platform_IsOneOfThreeOrUnknown(string? input, string expected)
        => Assert.Equal(expected, ClientErrorSanitizer.Platform(input));

    [Theory]
    [InlineData("1.4.2", "1.4.2")]
    [InlineData(" 2026.11.08+build7 ", "2026.11.08+build7")]
    [InlineData("1.0 <script>", "unknown")]
    [InlineData(null, "unknown")]
    public void Version_AcceptsOnlyVersionShapedText(string? input, string expected)
        => Assert.Equal(expected, ClientErrorSanitizer.Version(input));

    [Theory]
    [InlineData("js", "js")]
    [InlineData("PROMISE", "promise")]
    [InlineData("nonsense", "other")]
    [InlineData(null, "other")]
    public void Kind_IsFromAFixedSet(string? input, string expected)
        => Assert.Equal(expected, ClientErrorSanitizer.Kind(input));

    [Fact]
    public void Stack_KeepsFirstFramesOnly_WithoutHostsOrQueries()
    {
        var stack = ClientErrorSanitizer.Stack(
            "Error: boom\n at a (https://hudhudnest.com/main.js?v=1:10:5)\n at b (https://hudhudnest.com/main.js:11:5)\n at c\n at d\n at e\n at f");

        var frames = stack.Split(" | ");
        Assert.Equal(ClientErrorSanitizer.MaxStackFrames, frames.Length);
        Assert.DoesNotContain("hudhudnest.com", stack);
        Assert.DoesNotContain("?v=1", stack);
        Assert.Equal(string.Empty, ClientErrorSanitizer.Stack(null));
    }

    [Fact]
    public async Task Endpoint_AcceptsAReport_WithNoContent_AndRefusesEmptyAndOversizedOnes()
    {
        var client = _factory.CreateClient();

        var ok = await client.PostAsJsonAsync("/api/client-telemetry/errors", new
        {
            errors = new object[]
            {
                new { kind = "js", platform = "web", appVersion = "1.4.2", route = "/properties/12", name = "TypeError",
                      message = "x is undefined for a@b.com", source = "https://hudhudnest.com/main.js?x=1", line = 10, column = 5,
                      stack = "TypeError: x\n at f (main.js:10:5)" },
                new { kind = "nope", platform = "toaster", appVersion = "x y", route = (string?)null, name = (string?)null,
                      message = (string?)null, source = (string?)null, line = (int?)null, column = (int?)null, stack = (string?)null },
            }
        });
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);

        var empty = await client.PostAsJsonAsync("/api/client-telemetry/errors", new { errors = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

        var missing = await client.PostAsJsonAsync("/api/client-telemetry/errors", new { });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

        var tooLongMessage = await client.PostAsJsonAsync("/api/client-telemetry/errors",
            new { errors = new[] { new { kind = "js", message = new string('m', 5000) } } });
        Assert.Equal(HttpStatusCode.BadRequest, tooLongMessage.StatusCode);

        var huge = new StringContent("{\"errors\":[{\"message\":\"" + new string('x', 40_000) + "\"}]}", System.Text.Encoding.UTF8, "application/json");
        var tooBig = await client.PostAsync("/api/client-telemetry/errors", huge);
        Assert.True((int)tooBig.StatusCode is 413 or 400, $"got {(int)tooBig.StatusCode}");
    }

    [Fact]
    public void Controller_LogsOnlyTheFirstFiveReports_AndOnlySanitisedText()
    {
        var logger = new CapturingLogger<ClientTelemetryController>();
        var controller = new ClientTelemetryController(logger);
        var batch = new ClientErrorBatchDto
        {
            Errors = Enumerable.Range(0, 12).Select(i => new ClientErrorDto
            {
                Kind = "js",
                Platform = "web",
                Message = "failed for user" + i + "@example.com",
                Route = "/properties/987654321?token=abc",
            }).ToList(),
        };

        var result = controller.ReportErrors(batch);

        Assert.IsType<Microsoft.AspNetCore.Mvc.NoContentResult>(result);
        Assert.Equal(ClientTelemetryController.MaxReportsPerRequest, logger.Messages.Count);
        Assert.All(logger.Messages, message =>
        {
            Assert.DoesNotContain("@example.com", message);
            Assert.DoesNotContain("987654321", message);
            Assert.DoesNotContain("token=abc", message);
            Assert.Contains("/properties/:id", message);
        });
    }

    [Fact]
    public void Controller_SkipsNullEntries_AndRefusesAMissingBatch()
    {
        var logger = new CapturingLogger<ClientTelemetryController>();
        var controller = new ClientTelemetryController(logger);

        var withNull = controller.ReportErrors(new ClientErrorBatchDto { Errors = new List<ClientErrorDto> { null!, new() { Kind = "js" } } });
        var none = controller.ReportErrors(null);

        Assert.IsType<Microsoft.AspNetCore.Mvc.NoContentResult>(withNull);
        Assert.Single(logger.Messages);
        Assert.IsType<Microsoft.AspNetCore.Mvc.BadRequestObjectResult>(none);
    }

    private sealed class CapturingLogger<T> : Microsoft.Extensions.Logging.ILogger<T>
    {
        public List<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel,
            Microsoft.Extensions.Logging.EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }
}
