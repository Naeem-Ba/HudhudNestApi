using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Application.Common.Exceptions;

namespace HudhudNestApi.Security.RegionalAdministration;

/// <summary>
/// The gate of both regional surfaces, before any body is read: is the feature on, did the client try to name a
/// governorate, does the database say this person holds the permission now, and does a command carry its key. An
/// architecture test fails the build when an action of those controllers has no such attribute.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RegionalPermissionAttribute : Attribute, IAsyncAuthorizationFilter, IAsyncActionFilter
{
    private static readonly string[] ScopeParameters = ["governorateId", "governorate", "governorateIds", "scope", "scopeGovernorateId", "actorId"];

    /// <param name="permission">A name from <see cref="AdminPermissions"/>.</param>
    public RegionalPermissionAttribute(string permission) => Permission = AdminPermissions.All[permission];

    public AdminPermission Permission { get; }

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        var provincial = http.IsProvincialSurface();
        if (provincial && RefuseSurface(context)) return;

        var scope = await http.RequestServices.GetRequiredService<IAdminScopeResolver>().ResolveAsync(
            http.RegionalUserId(), Permission, provincial, http.MfaEvidence(), http.RequestAborted);

        if (!HttpMethods.IsGet(http.Request.Method) && !HttpMethods.IsHead(http.Request.Method) && http.IdempotencyKey() is null)
        {
            context.Result = Error(StatusCodes.Status422UnprocessableEntity, "Validation Failed", AdministrationErrorCodes.IdempotencyKeyRequired,
                "Send an Idempotency-Key header with a new UUID for each command.");
            return;
        }
        http.Items[RegionalHttpContextExtensions.ScopeItem] = scope;
    }

    /// <summary>
    /// The caller learns only "not found". The log says who asked for what outside their governorate, so that somebody
    /// trying identifiers can be noticed.
    /// </summary>
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var executed = await next();
        var http = context.HttpContext;
        if (executed.Exception is not NotFoundException || http.Items[RegionalHttpContextExtensions.ScopeItem] is not AdminScope.Governorate scope) return;
        http.RequestServices.GetRequiredService<ILogger<RegionalPermissionAttribute>>().LogWarning(
            "REGIONAL_RESOURCE_NOT_IN_SCOPE. ActorId={ActorId}, AssignmentId={AssignmentId}, Governorate={Governorate}, Permission={Permission}, ResourceId={ResourceId}",
            scope.ActorId, scope.AssignmentId, scope.GovernorateId, Permission.Name, context.RouteData.Values["id"]);
    }

    /// <summary>Shared with the one provincial action that needs no permission.</summary>
    internal static bool RefuseSurface(AuthorizationFilterContext context)
    {
        var http = context.HttpContext;
        if (!http.RequestServices.GetRequiredService<IOptionsSnapshot<RegionalAdministrationOptions>>().Value.Enabled)
        {
            context.Result = Error(StatusCodes.Status404NotFound, "Not Found", AdministrationErrorCodes.NotFound, "Resource not found.");
            return true;
        }
        if (http.Request.Query.Keys.Any(k => ScopeParameters.Contains(k, StringComparer.OrdinalIgnoreCase)))
        {
            context.Result = Error(StatusCodes.Status422UnprocessableEntity, "Validation Failed", AdministrationErrorCodes.ScopeParameter,
                "The governorate comes from your assignment and cannot be sent.");
            return true;
        }
        return false;
    }

    private static ObjectResult Error(int status, string title, string code, string message) =>
        new(new { title, status, message, code }) { StatusCode = status };
}

/// <summary>GET /api/provincial/me only: it must answer before the assignment is active, to say what is still missing.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RegionalSelfStatusAttribute : Attribute, IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context) => RegionalPermissionAttribute.RefuseSurface(context);
}
