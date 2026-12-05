using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Common.Security;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Security.AdminMfa;

/// <summary>
/// Security audit 2026-12-05, B-01. Runs after UseAuthorization. An endpoint counts as administrative when its
/// authorization metadata names the Admin role or one of the payment policies (both are Admin-only). Such a call needs
/// an access token carrying the <c>mfa</c> claim, which only POST /api/auth/mfa/verify mints. One check for every
/// login method (email, phone, Google, Apple), because it sits on the token, not on the sign-in.
/// </summary>
public sealed class AdminMfaEnforcementMiddleware
{
    private readonly RequestDelegate _next;
    private readonly IOptionsMonitor<AdminMfaOptions> _options;
    private readonly ILogger<AdminMfaEnforcementMiddleware> _logger;

    public AdminMfaEnforcementMiddleware(
        RequestDelegate next,
        IOptionsMonitor<AdminMfaOptions> options,
        ILogger<AdminMfaEnforcementMiddleware> logger)
    {
        _next = next;
        _options = options;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var mode = _options.CurrentValue.Mode;
        if (mode == AdminMfaMode.Off || !RequiresAdminMfa(context))
        {
            await _next(context);
            return;
        }

        if (context.User.HasClaim(CustomClaimTypes.MfaVerified, "1"))
        {
            await _next(context);
            return;
        }

        if (mode == AdminMfaMode.Observe)
        {
            _logger.LogWarning(
                "Administrative call without a verified second factor (observe mode): {Method} {Path}",
                context.Request.Method,
                context.Request.Path);
            await _next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(new
        {
            title = "Forbidden",
            status = StatusCodes.Status403Forbidden,
            code = "ADMIN_MFA_REQUIRED",
            message = "Administrative actions need a verified authenticator code."
        });
    }

    internal static bool RequiresAdminMfa(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated != true)
            return false;

        var endpoint = context.GetEndpoint();
        if (endpoint is null || endpoint.Metadata.GetMetadata<AllowWithoutAdminMfaAttribute>() is not null)
            return false;

        return endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(IsAdminOnly);
    }

    private static bool IsAdminOnly(IAuthorizeData data)
    {
        if (data.Policy is PaymentPolicies.Read or PaymentPolicies.Manage)
            return true;

        return data.Roles is { Length: > 0 } roles &&
               roles.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Contains(RoleNames.Admin, StringComparer.OrdinalIgnoreCase) &&
               roles.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Length == 1;
    }
}
