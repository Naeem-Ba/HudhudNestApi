using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.RateLimiting;

namespace HudhudNestApi.Security.RateLimiting;

/// <summary>
/// Security audit 2026-12-05, B-03. Any authenticated write (POST/PUT/PATCH/DELETE) that names no rate-limit policy of its
/// own gets <see cref="PolicyName"/>, so one account cannot hammer a write endpoint nobody thought to limit. Endpoints
/// with their own [EnableRateLimiting] or [DisableRateLimiting] (on the action or its controller) are left alone, and so
/// are anonymous ones, which all carry explicit policies already. Both limiters (in-process and Redis) read this same
/// endpoint metadata, so the policy must exist in both.
/// </summary>
public sealed class DefaultWriteRateLimitConvention : IActionModelConvention
{
    public const string PolicyName = "default-write";

    private static readonly HashSet<string> UnsafeMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "POST", "PUT", "PATCH", "DELETE"
    };

    public void Apply(ActionModel action)
    {
        if (HasRateLimitAttribute(action.Attributes) || HasRateLimitAttribute(action.Controller.Attributes))
            return;

        if (action.Attributes.OfType<IAllowAnonymous>().Any() || action.Controller.Attributes.OfType<IAllowAnonymous>().Any())
            return;

        foreach (var selector in action.Selectors)
        {
            var methods = selector.ActionConstraints
                .OfType<Microsoft.AspNetCore.Mvc.ActionConstraints.HttpMethodActionConstraint>()
                .SelectMany(c => c.HttpMethods)
                .ToArray();

            if (methods.Length > 0 && methods.Any(UnsafeMethods.Contains))
                selector.EndpointMetadata.Add(new EnableRateLimitingAttribute(PolicyName));
        }
    }

    private static bool HasRateLimitAttribute(IReadOnlyList<object> attributes)
        => attributes.Any(a => a is EnableRateLimitingAttribute or DisableRateLimitingAttribute);
}
