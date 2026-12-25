using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Security.RegionalAdministration;

/// <summary>
/// On an administration endpoint that existed before regional administration: an administrator with an interest in the
/// subject is refused, and another one decides. CentralConflictCoverageTests fails when a changing endpoint has neither
/// this attribute nor a stated reason.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class RefusesConflictAttribute : ActionFilterAttribute
{
    public RefusesConflictAttribute(CentralSubject subject, string idParameter)
    {
        Subject = subject;
        IdParameter = idParameter;
    }

    public CentralSubject Subject { get; }

    /// <summary>The action's parameter that holds the subject's id.</summary>
    public string IdParameter { get; }

    /// <summary>The endpoint also serves the owner, who acts in their own right and not as an administrator.</summary>
    public bool OwnerEndpoint { get; init; }

    public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var http = context.HttpContext;
        if ((!OwnerEndpoint || http.User.IsInRole(RoleNames.Admin)) && context.ActionArguments[IdParameter] is Guid id)
        {
            var action = (ControllerActionDescriptor)context.ActionDescriptor;
            await http.RequestServices.GetRequiredService<IAdministrativeDecisionEngine>().EnsureNoConflictAsync(
                Subject, id, $"{action.ControllerName}.{action.ActionName}", http.RegionalUserId(), OwnerEndpoint, http.RequestAborted);
        }
        await next();
    }
}
