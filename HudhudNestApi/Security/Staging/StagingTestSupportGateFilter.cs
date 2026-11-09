using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace HudhudNestApi.Security.Staging;

/// <summary>
/// Staging automation endpoints answer 404 to anyone who is not Staging automation, and they do so
/// before the request body is read.
///
/// Without this, an [ApiController] action validates its model first, so a Production caller who posts an
/// empty or partial JSON body to /api/staging-test-support/cleanup got a 400 that listed the fields of the
/// request (RunId, UserIds, PropertyIds), which proves the route exists (QA Phase 27, P27-D01). A resource
/// filter runs before model binding, so the gate decides first and a stranger sees the same 404 as for any
/// other route that is not there. The action keeps its own check as a second line of defence.
/// </summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class StagingTestSupportGateAttribute : Attribute, IFilterFactory
{
    public bool IsReusable => true;

    public IFilterMetadata CreateInstance(IServiceProvider serviceProvider) =>
        new Gate(
            serviceProvider.GetRequiredService<IConfiguration>(),
            serviceProvider.GetRequiredService<IHostEnvironment>());

    private sealed class Gate(IConfiguration configuration, IHostEnvironment environment) : IResourceFilter
    {
        public void OnResourceExecuting(ResourceExecutingContext context)
        {
            if (!StagingTestSupportAuthorization.IsAuthorized(context.HttpContext.Request, configuration, environment))
                context.Result = new NotFoundResult();
        }

        public void OnResourceExecuted(ResourceExecutedContext context)
        {
        }
    }
}
