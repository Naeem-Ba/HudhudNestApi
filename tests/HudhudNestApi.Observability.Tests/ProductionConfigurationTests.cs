using System.Text.Json;
using HudhudNestApi.Observability;
using Xunit;

namespace HudhudNestApi.Observability.Tests;

public sealed class ProductionConfigurationTests
{
    [Fact]
    public void Complete_secure_configuration_is_valid()
    {
        var options = ValidOptions();

        Assert.True(HudhudNestApiObservabilityValidator.IsValidProductionConfiguration(options));
    }

    [Theory]
    [InlineData("not-a-uri", false)]
    [InlineData("http://collector.example.com:4317", false)]
    [InlineData("http://203.0.113.10:4317", false)]
    [InlineData("http://172.32.0.5:4317", false)]
    [InlineData("ftp://otel-collector:4317", false)]
    [InlineData("https://collector:4317", true)]
    [InlineData("http://otel-collector:4317", true)]
    public void Invalid_production_otlp_configuration_is_rejected(
        string endpoint,
        bool requireMissingAuthentication)
    {
        var options = ValidOptions();
        options.Otlp.Endpoint = endpoint;
        options.Otlp.RequireAuthentication = requireMissingAuthentication;
        options.Otlp.Headers = requireMissingAuthentication ? null : "authorization=test";

        Assert.False(HudhudNestApiObservabilityValidator.IsValidProductionConfiguration(options));
    }

    [Theory]
    [InlineData("http://otel-collector:4317")]
    [InlineData("http://otel-collector:4318")]
    [InlineData("http://localhost:4317")]
    [InlineData("http://127.0.0.1:4317")]
    [InlineData("http://[::1]:4317")]
    [InlineData("http://10.1.2.3:4317")]
    [InlineData("http://172.30.10.4:4317")]
    [InlineData("http://192.168.1.5:4317")]
    [InlineData("http://[fd00::5]:4317")]
    public void Plain_http_to_a_private_network_collector_is_valid(string endpoint)
    {
        var options = ValidOptions();
        options.Otlp.Endpoint = endpoint;

        Assert.True(HudhudNestApiObservabilityValidator.IsValidProductionConfiguration(options));
    }

    [Theory]
    [InlineData("http://collector.example.com:4317")]
    [InlineData("http://otel.hudhudnest.com:4317")]
    [InlineData("http://203.0.113.10:4317")]
    [InlineData("http://172.15.0.1:4317")]
    [InlineData("http://[2001:db8::1]:4317")]
    public void Plain_http_to_a_public_collector_is_rejected(string endpoint)
    {
        var options = ValidOptions();
        options.Otlp.Endpoint = endpoint;

        Assert.False(HudhudNestApiObservabilityValidator.IsValidProductionConfiguration(options));
    }

    [Fact]
    public void Private_http_collector_still_needs_headers_when_authentication_is_required()
    {
        var options = ValidOptions();
        options.Otlp.Endpoint = "http://otel-collector:4317";
        options.Otlp.RequireAuthentication = true;
        options.Otlp.Headers = null;

        Assert.False(HudhudNestApiObservabilityValidator.IsValidProductionConfiguration(options));
    }

    [Fact]
    public void Invalid_sampling_ratio_is_rejected()
    {
        var options = ValidOptions();
        options.Tracing.SamplingRatio = 0;

        Assert.False(HudhudNestApiObservabilityValidator.IsValidProductionConfiguration(options));
    }

    [Fact]
    public void Production_configuration_without_external_otlp_export_is_valid()
    {
        var options = ValidOptions();
        options.ServiceVersion = null;
        options.Environment = null;
        options.Otlp.Endpoint = null;
        options.Otlp.Headers = null;
        options.Otlp.RequireAuthentication = false;

        Assert.True(HudhudNestApiObservabilityValidator.IsValidProductionConfiguration(options));
    }

    [Fact]
    public void Testing_environment_disables_observability_hosted_services()
    {
        var repositoryRoot = FindRepositoryRoot();
        var settingsPath = Path.Combine(
            repositoryRoot,
            "HudhudNestApi",
            "appsettings.Testing.json");

        using var document = JsonDocument.Parse(File.ReadAllText(settingsPath));

        Assert.False(document.RootElement
            .GetProperty("Observability")
            .GetProperty("Enabled")
            .GetBoolean());
    }

    [Theory]
    [InlineData(true, "https://collector:4317", true)]
    [InlineData(true, "", false)]
    [InlineData(true, null, false)]
    [InlineData(false, "https://collector:4317", false)]
    public void Exporter_exists_only_when_enabled_and_an_endpoint_is_set(bool enabled, string? endpoint, bool expected)
    {
        var options = ValidOptions();
        options.Enabled = enabled;
        options.Otlp.Endpoint = endpoint;

        Assert.Equal(expected, HudhudNestApiObservabilityValidator.HasExporter(options));
    }

    [Theory]
    [InlineData(true, "", true)]
    [InlineData(true, "https://collector:4317", false)]
    [InlineData(false, "", false)]
    public void Production_without_an_exporter_warns_at_startup(bool isProduction, string endpoint, bool expectedWarning)
    {
        var options = ValidOptions();
        options.Otlp.Endpoint = endpoint;
        var logger = new CapturingLogger();

        var warned = HudhudNestApiObservabilityValidator.WarnWhenProductionExportsNothing(isProduction, options, logger);

        Assert.Equal(expectedWarning, warned);
        Assert.Equal(expectedWarning ? 1 : 0, logger.Warnings.Count);
    }

    private sealed class CapturingLogger : Microsoft.Extensions.Logging.ILogger
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel,
            Microsoft.Extensions.Logging.EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == Microsoft.Extensions.Logging.LogLevel.Warning)
                Warnings.Add(formatter(state, exception));
        }
    }

    private static HudhudNestApiObservabilityOptions ValidOptions() => new()
    {
        Enabled = true,
        ServiceName = "hudhudnest-api",
        ServiceNamespace = "yaqeen-real-estate",
        ServiceVersion = "1.0.0",
        Environment = "Production",
        Otlp = new HudhudNestApiOtlpOptions
        {
            Endpoint = "https://collector:4317",
            Protocol = "grpc",
            Headers = "authorization=test",
            RequireAuthentication = true
        }
    };

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "HudhudNestApi.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            "Could not locate repository root containing HudhudNestApi.sln.");
    }
}
