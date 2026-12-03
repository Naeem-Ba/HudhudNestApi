using Microsoft.Extensions.Logging;
namespace HudhudNestApi.Observability;

public static class HudhudNestApiObservabilityValidator
{
    /// <summary>
    /// True when telemetry is both switched on and has somewhere to go. An empty OTLP endpoint is legal (local
    /// runs) but in Production it means traces and metrics are collected and then dropped, silently.
    /// </summary>
    public static bool HasExporter(HudhudNestApiObservabilityOptions options) =>
        options.Enabled && !string.IsNullOrWhiteSpace(options.Otlp.Endpoint);

    /// <summary>
    /// QA Phase 21, P21-D02: an empty endpoint passes validation, so a Production instance that forgot it boots
    /// normally and exports nothing. Says so at start-up instead of staying silent. Returns whether it warned.
    /// </summary>
    public static bool WarnWhenProductionExportsNothing(
        bool isProduction,
        HudhudNestApiObservabilityOptions options,
        Microsoft.Extensions.Logging.ILogger logger)
    {
        if (!isProduction || HasExporter(options))
            return false;

        logger.LogWarning(
            "Observability is not exporting: Observability:Enabled is false or Observability:Otlp:Endpoint is empty. " +
            "Production traces and metrics are dropped and no alert can fire. " +
            "Set Observability__Otlp__Endpoint (and Observability__Otlp__Headers).");
        return true;
    }

    /// <summary>
    /// Plain HTTP is accepted only for a collector on the same host or compose network: a loopback address or a
    /// single-label name (for example <c>otel-collector</c>) that cannot be resolved outside that network. Such
    /// traffic never leaves the machine, so TLS and an auth header add nothing. Any dotted public name, or any
    /// other scheme, still needs HTTPS.
    /// </summary>
    public static bool IsInternalCollector(Uri endpoint)
    {
        if (!endpoint.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
            return false;

        if (endpoint.IsLoopback)
            return true;

        var host = endpoint.IdnHost;
        return host.Length > 0 &&
               !host.Contains('.') &&
               !host.Contains(':');
    }

    public static bool IsValidProductionConfiguration(HudhudNestApiObservabilityOptions options)
    {
        var hasOtlpEndpoint = !string.IsNullOrWhiteSpace(options.Otlp.Endpoint);
        var hasValidOtlpConfiguration = !hasOtlpEndpoint ||
            (Uri.TryCreate(options.Otlp.Endpoint, UriKind.Absolute, out var endpoint) &&
             (IsInternalCollector(endpoint) ||
              (endpoint.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
               (!options.Otlp.RequireAuthentication ||
                !string.IsNullOrWhiteSpace(options.Otlp.Headers)))));

        return options.Enabled &&
               !string.IsNullOrWhiteSpace(options.ServiceName) &&
               !string.IsNullOrWhiteSpace(options.ServiceNamespace) &&
               options.Tracing.Enabled &&
               options.Metrics.Enabled &&
               options.Tracing.SamplingRatio is > 0 and <= 1 &&
               options.Otlp.ExportTimeoutMilliseconds is >= 1_000 and <= 60_000 &&
               hasValidOtlpConfiguration;
    }
}
