using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using HudhudNestApi.Controllers;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Security;
using HudhudNestApi.Security.RegionalAdministration;

namespace HudhudNestApi.Architecture.Tests.Api;

/// <summary>
/// No administrator decides about their own interests. Every administration endpoint that changes something either refuses
/// a conflict of interest or is listed here with the reason why the rule has nothing to hold on to.
/// </summary>
public sealed class CentralConflictCoverageTests
{
    private const string InHandler = "its command handler or the decision engine checks";
    private const string Platform = "platform data or content, no person's listing, office, request or money";

    private const string Accounts = "account administration; nobody changes their own account there, and see ADR-8 for new administrators";

    private static readonly Dictionary<string, string> Exempt = new()
    {
        ["AdminAgencies.SetVerification"] = InHandler,
        ["Admin.TakeDownListing"] = InHandler,
        ["Admin.RestoreListing"] = InHandler,
        ["AdminShortStay.TakeDown"] = InHandler,
        ["AdminShortStay.Restore"] = InHandler,
        ["AdminServiceProviders.RequestInfo"] = InHandler,
        ["AdminServiceProviders.Approve"] = InHandler,
        ["AdminServiceProviders.Reject"] = InHandler,
        ["AdminServiceProviders.UpdateProvider"] = InHandler,
        ["AdminServiceProviders.Suspend"] = InHandler,
        ["AdminServiceProviders.Reactivate"] = InHandler,
        ["AdminServiceProviders.Revoke"] = InHandler,
        ["AdminServiceProviders.SetVerification"] = InHandler,
        ["ServiceProviders.SetVerification"] = InHandler,
        ["AdminServiceRequests.ResolveReviewReport"] = InHandler,
        ["AdminServiceRequests.SetReviewVisibility"] = InHandler,
        ["Admin.AssignRole"] = Accounts,
        ["Admin.RemoveRole"] = Accounts,
        ["Admin.UpdateRole"] = Accounts,
        ["Admin.DisableUser"] = Accounts,
        ["Admin.EnableUser"] = Accounts,
        ["AdminInvestments.CreateProject"] = "a draft; approving it needs another administrator and is checked",
        ["AdminPayments.AddNote"] = "a note, no decision",
        ["AdminPayments.Resync"] = "stores the payment provider's answer, decides nothing",
        ["AdminPayments.Reconcile"] = "stores the payment provider's answer, decides nothing",
        ["AdminPayments.Reprocess"] = "stores the payment provider's answer, decides nothing",
        ["AdminPayments.UpdateProvider"] = Platform,
        ["AdminFoundingOffices.SetTarget"] = Platform,
        ["AdminFoundingOffices.CancelTarget"] = Platform,
        ["ServiceProviders.Create"] = "checks the user and the office named in the body",
        ["AdminLeads.WithdrawMarketing"] = "only ever withdraws a consent",
    };

    /// <summary>Whole controllers without a person's interest behind the id, and account administration with its own rules.</summary>
    private static readonly Dictionary<Type, string> ExemptControllers = new()
    {
        [typeof(AdminRegionalController)] = InHandler,
        [typeof(AdminLocationsController)] = Platform,
        [typeof(AdminHomeCardsController)] = Platform,
        [typeof(AdminAppReleasesController)] = Platform,
        [typeof(AdminLegalHoldsController)] = "places or releases a hold on deletion; changes no listing or office",
        [typeof(SocialDistributionController)] = Platform,
        [typeof(ContactController)] = Platform,
        [typeof(CurrenciesController)] = Platform,
        [typeof(LocationSuggestionsController)] = Platform,
        [typeof(OffersController)] = "campaign offers of the platform, not offers on a listing",
        [typeof(LookupsController)] = Platform,
        [typeof(SiteSocialLinksController)] = Platform,
        [typeof(AdminMfaController)] = "the administrator's own second factor",
    };

    private static readonly string[] SharedWithOwners =
    [
        "Properties.Publish", "Properties.Unpublish", "Properties.ConfirmAvailability", "PropertyImages.Delete", "Reviews.Delete", "ServiceRequests.Cancel",
    ];

    private static string NameOf(MethodInfo m) => $"{m.DeclaringType!.Name[..^"Controller".Length]}.{m.Name}";

    private static List<MethodInfo> ChangingActions() => [.. typeof(AdminController).Assembly.GetTypes()
        .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
        .SelectMany(t => t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
        .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any(a => a.HttpMethods.Any(v => v is not ("GET" or "HEAD"))))];

    private static bool ForAdministrators(MethodInfo m) => m.GetCustomAttributes<AuthorizeAttribute>()
        .Concat(m.DeclaringType!.GetCustomAttributes<AuthorizeAttribute>())
        .Any(a => a.Roles?.Split(',').Select(r => r.Trim()).Contains(RoleNames.Admin) == true || a.Policy == PaymentPolicies.Manage);

    [Fact]
    public void EveryChangingAdministrationAction_RefusesConflictsOrSaysWhyNot()
    {
        var missing = ChangingActions().Where(ForAdministrators)
            .Where(m => m.GetCustomAttribute<RefusesConflictAttribute>() is null
                && !ExemptControllers.ContainsKey(m.DeclaringType!) && !Exempt.ContainsKey(NameOf(m)))
            .Select(NameOf).Order().ToList();
        Assert.True(missing.Count == 0, "Add [RefusesConflict] or a reason: " + string.Join(", ", missing));
    }

    [Fact]
    public void EndpointsSharedWithOwners_CheckTheAdministrator()
    {
        var actions = ChangingActions().ToLookup(NameOf);
        foreach (var name in SharedWithOwners)
            Assert.All(Assert.Single(actions[name].GroupBy(m => m.Name)), m => Assert.True(m.GetCustomAttribute<RefusesConflictAttribute>()?.OwnerEndpoint, name));
    }

    [Fact]
    public void EveryAttribute_NamesAGuidParameterOfItsAction()
    {
        foreach (var action in ChangingActions())
            if (action.GetCustomAttribute<RefusesConflictAttribute>() is { } attribute)
                Assert.True(action.GetParameters().Any(p => p.Name == attribute.IdParameter && p.ParameterType == typeof(Guid)), NameOf(action));
    }

    [Fact]
    public void EveryException_StillExists()
    {
        var names = ChangingActions().Select(NameOf).ToHashSet();
        Assert.All(Exempt.Keys, key => Assert.Contains(key, names));
    }
}
