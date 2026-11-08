using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using HudhudNestApi.Application.Common.Observability;
using HudhudNestApi.Observability;

namespace HudhudNestApi.Controllers;

/// <summary>
/// Receives the unhandled errors the web and mobile app catch in their own code (QA phase 21, D07), so a crash on a
/// user's phone reaches someone without a third-party crash service. Same shape as the CSP report endpoint: anonymous
/// by nature, so it keeps almost nothing. Each report is reduced by <see cref="ClientErrorSanitizer"/>, written to the
/// log at Warning level and counted in <c>hudhudnest_client_errors_total</c>. Nothing is stored in the database, no
/// account id, no IP address and no device identifier is read, and no cookie is set.
/// </summary>
[ApiController]
[Route("api/client-telemetry")]
public sealed class ClientTelemetryController : ControllerBase
{
    internal const int MaxBodyBytes = 16 * 1024;
    internal const int MaxReportsPerRequest = 5;
    private readonly ILogger<ClientTelemetryController> _logger;

    public ClientTelemetryController(ILogger<ClientTelemetryController> logger) => _logger = logger;

    [HttpPost("errors")]
    [AllowAnonymous]
    [EnableRateLimiting("client-telemetry")]
    [RequestSizeLimit(MaxBodyBytes)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public IActionResult ReportErrors([FromBody] ClientErrorBatchDto? batch)
    {
        if (batch?.Errors is not { Count: > 0 } errors)
            return BadRequest(new { message = "At least one error report is required." });

        foreach (var error in errors.Take(MaxReportsPerRequest))
        {
            if (error is null) continue;
            Record(error);
        }

        return NoContent();
    }

    private void Record(ClientErrorDto error)
    {
        var kind = ClientErrorSanitizer.Kind(error.Kind);
        var platform = ClientErrorSanitizer.Platform(error.Platform);
        ApplicationTelemetry.RecordClientError(kind, platform);

        _logger.LogWarning(
            "Client error {Kind} on {Platform} {AppVersion} at {Route}: {Name}: {Message} [{Source}:{Line}:{Column}] {Stack}",
            kind,
            platform,
            ClientErrorSanitizer.Version(error.AppVersion),
            ClientErrorSanitizer.NormalizeRoute(error.Route),
            ClientErrorSanitizer.Clean(error.Name, ClientErrorSanitizer.MaxNameLength),
            ClientErrorSanitizer.Clean(error.Message, ClientErrorSanitizer.MaxMessageLength),
            ClientErrorSanitizer.NormalizeRoute(error.Source),
            Math.Clamp(error.Line ?? 0, 0, 1_000_000),
            Math.Clamp(error.Column ?? 0, 0, 1_000_000),
            ClientErrorSanitizer.Stack(error.Stack));
    }
}

public sealed class ClientErrorBatchDto
{
    public List<ClientErrorDto>? Errors { get; set; }
}

public sealed class ClientErrorDto
{
    [MaxLength(32)] public string? Kind { get; set; }
    [MaxLength(16)] public string? Platform { get; set; }
    [MaxLength(40)] public string? AppVersion { get; set; }
    [MaxLength(300)] public string? Route { get; set; }
    [MaxLength(120)] public string? Name { get; set; }
    [MaxLength(2000)] public string? Message { get; set; }
    [MaxLength(300)] public string? Source { get; set; }
    public int? Line { get; set; }
    public int? Column { get; set; }
    [MaxLength(4000)] public string? Stack { get; set; }
}
