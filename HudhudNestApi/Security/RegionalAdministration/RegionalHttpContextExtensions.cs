using System.Globalization;
using System.Security.Claims;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Application.Common.Security;
using HudhudNestApi.Domain.Administration.Enums;

namespace HudhudNestApi.Security.RegionalAdministration;

/// <summary>Everything the regional controllers read from a request, in one place.</summary>
public static class RegionalHttpContextExtensions
{
    internal const string ScopeItem = "RegionalScope";
    public const string ProvincialPrefix = "/api/provincial";

    public static bool IsProvincialSurface(this HttpContext http) =>
        http.Request.Path.StartsWithSegments(ProvincialPrefix, StringComparison.OrdinalIgnoreCase);

    public static Guid RegionalUserId(this HttpContext http) =>
        Guid.TryParse(http.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? http.User.FindFirstValue("sub"), out var id)
            ? id : throw new UnauthorizedAccessException();

    public static MfaEvidence MfaEvidence(this HttpContext http)
    {
        var at = long.TryParse(http.User.FindFirstValue(CustomClaimTypes.MfaVerifiedAt), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            && seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            ? DateTimeOffset.FromUnixTimeSeconds(seconds) : (DateTimeOffset?)null;
        return new(http.User.HasClaim(CustomClaimTypes.MfaVerified, "1"), at);
    }

    public static Guid? IdempotencyKey(this HttpContext http) =>
        http.Request.Headers.TryGetValue("Idempotency-Key", out var values) && values.Count == 1
            && Guid.TryParse(values[0], out var key) && key != Guid.Empty ? key : null;

    public static DecisionContext DecisionContext(this HttpContext http) => new(
        http.Items["CorrelationId"] as string ?? http.TraceIdentifier,
        http.IsProvincialSurface() ? DecisionSource.ProvincialApi : DecisionSource.AdminApi,
        http.IdempotencyKey(), http.Connection.RemoteIpAddress?.ToString() ?? "unknown");

    /// <summary>Set by <see cref="RegionalPermissionAttribute"/>. A missing one is a programming error, never "no limit".</summary>
    public static AdminScope RegionalScope(this HttpContext http) =>
        http.Items[ScopeItem] as AdminScope ?? throw new InvalidOperationException("The action has no RegionalPermission attribute.");

    public static AdminScope.Governorate ProvincialScope(this HttpContext http) => (AdminScope.Governorate)http.RegionalScope();
    public static AdminScope.Central CentralScope(this HttpContext http) => (AdminScope.Central)http.RegionalScope();
}
