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

    public static bool IsValidProductionConfiguration(HudhudNestApiObservabilityOptions options)
    {
        var hasOtlpEndpoint = !string.IsNullOrWhiteSpace(options.Otlp.Endpoint);
        var hasValidOtlpConfiguration = !hasOtlpEndpoint ||
            (Uri.TryCreate(options.Otlp.Endpoint, UriKind.Absolute, out var endpoint) &&
             (endpoint.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
              IsPrivateNetworkHttpEndpoint(endpoint)) &&
             (!options.Otlp.RequireAuthentication ||
              !string.IsNullOrWhiteSpace(options.Otlp.Headers)));

        return options.Enabled &&
               !string.IsNullOrWhiteSpace(options.ServiceName) &&
               !string.IsNullOrWhiteSpace(options.ServiceNamespace) &&
               options.Tracing.Enabled &&
               options.Metrics.Enabled &&
               options.Tracing.SamplingRatio is > 0 and <= 1 &&
               options.Otlp.ExportTimeoutMilliseconds is >= 1_000 and <= 60_000 &&
               hasValidOtlpConfiguration;
    }

    /// <summary>
    /// Plain HTTP is accepted only for a collector that cannot be on the public internet: a single-label host
    /// (a Docker/Compose service name such as "otel-collector"), loopback, or an RFC 1918 / unique-local address.
    /// On the VPS the collector runs on the same host's private Docker network, so the traffic never leaves the
    /// machine; every other host still requires HTTPS (the rule this check was written for on Render).
    /// </summary>
    internal static bool IsPrivateNetworkHttpEndpoint(Uri endpoint)
    {
        if (!endpoint.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (endpoint.IsLoopback)
        {
            return true;
        }

        if (System.Net.IPAddress.TryParse(endpoint.IdnHost, out var address))
        {
            if (address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }

            if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                var b = address.GetAddressBytes();
                return b[0] == 10 ||
                       (b[0] == 172 && b[1] is >= 16 and <= 31) ||
                       (b[0] == 192 && b[1] == 168);
            }

            return address.IsIPv6UniqueLocal;
        }

        return endpoint.HostNameType == UriHostNameType.Dns &&
               !endpoint.Host.Contains('.', StringComparison.Ordinal);
    }
}
