using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;

namespace HudhudNestApi.Architecture.Tests.Api;

/// <summary>Guards the payment rules that must never be weakened by a later change.</summary>
public sealed class PaymentGuardTests
{
    private static readonly Assembly ApiAssembly = typeof(Program).Assembly;

    private static IEnumerable<Type> PaymentControllers()
        => ApiAssembly.GetTypes().Where(t => typeof(ControllerBase).IsAssignableFrom(t) && t.Name.Contains("Payment", StringComparison.Ordinal));

    [Fact(DisplayName = "No payment endpoint can mark an order paid by hand")]
    public void NoManualMarkPaid()
    {
        var offenders = PaymentControllers()
            .SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any())
            .Where(m => System.Text.RegularExpressions.Regex.IsMatch(m.Name, "mark.?(paid|succe)|force.?(paid|succe)|set.?paid|confirm.?paid", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
                || m.GetCustomAttributes<HttpMethodAttribute>().Any(a => a.Template is not null &&
                    System.Text.RegularExpressions.Regex.IsMatch(a.Template, "mark-?paid|force-?paid|set-?paid", System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
            .Select(m => $"{m.DeclaringType!.Name}.{m.Name}")
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact(DisplayName = "Every admin payment endpoint requires a payment policy")]
    public void AdminPayments_AreProtected()
    {
        var controller = PaymentControllers().Single(c => c.Name == "AdminPaymentsController");
        var actions = controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any()).ToList();
        Assert.NotEmpty(actions);
        var unprotected = actions.Where(m =>
            !m.GetCustomAttributes<AuthorizeAttribute>().Concat(controller.GetCustomAttributes<AuthorizeAttribute>())
                .Any(a => a.Policy is not null && a.Policy.StartsWith("Payments.", StringComparison.Ordinal))
            || m.GetCustomAttributes<AllowAnonymousAttribute>().Any()).Select(m => m.Name).ToList();
        Assert.Empty(unprotected);
    }

    [Fact(DisplayName = "Only the provider webhook route of the payment area is anonymous")]
    public void OnlyWebhookIsAnonymous()
    {
        var anonymous = PaymentControllers()
            .Where(c => c.GetCustomAttributes<AllowAnonymousAttribute>().Any() || c.GetMethods().Any(m => m.GetCustomAttributes<AllowAnonymousAttribute>().Any()))
            .Select(c => c.Name)
            .ToList();
        Assert.Equal(["PaymentWebhooksController"], anonymous);
    }
}
