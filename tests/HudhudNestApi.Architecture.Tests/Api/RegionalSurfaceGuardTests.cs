using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using HudhudNestApi.Application.Administration;
using HudhudNestApi.Controllers;
using HudhudNestApi.Security.RegionalAdministration;

namespace HudhudNestApi.Architecture.Tests.Api;

/// <summary>What every action of the two regional controllers must have, so that a new one cannot be added without it.</summary>
public sealed class RegionalSurfaceGuardTests
{
    private static IEnumerable<MethodInfo> ActionsOf(Type controller) => controller
        .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
        .Where(m => m.GetCustomAttributes<HttpMethodAttribute>().Any());

    public static TheoryData<string> Actions()
    {
        var data = new TheoryData<string>();
        foreach (var action in ActionsOf(typeof(ProvincialController)).Concat(ActionsOf(typeof(AdminRegionalController))))
            data.Add($"{action.DeclaringType!.Name}.{action.Name}");
        return data;
    }

    private static MethodInfo Find(string name) => ActionsOf(typeof(ProvincialController)).Concat(ActionsOf(typeof(AdminRegionalController)))
        .Single(m => $"{m.DeclaringType!.Name}.{m.Name}" == name);

    [Theory]
    [MemberData(nameof(Actions))]
    public void EveryAction_NamesItsPermission(string name)
    {
        var action = Find(name);
        if (name == $"{nameof(ProvincialController)}.{nameof(ProvincialController.Me)}")
        {
            Assert.NotNull(action.GetCustomAttribute<RegionalSelfStatusAttribute>());
            return;
        }
        var permission = action.GetCustomAttribute<RegionalPermissionAttribute>();
        Assert.True(permission is not null, $"{name} has no RegionalPermission attribute.");
        Assert.True(action.DeclaringType != typeof(ProvincialController) || permission.Permission.Provincial,
            $"{name} asks for {permission.Permission.Name}, which only central administration holds.");
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void ProvincialActions_HaveNoPlaceForAScope(string name)
    {
        var action = Find(name);
        if (action.DeclaringType != typeof(ProvincialController)) return;
        string[] forbidden = ["governorateid", "governorate", "scope", "actorid", "actoruserid", "assignmentid", "status"];
        foreach (var parameter in action.GetParameters().Where(p => p.ParameterType != typeof(CancellationToken)))
        {
            var isFilter = parameter.GetCustomAttribute<FromQueryAttribute>() is not null && parameter.Name == "status";
            Assert.True(isFilter || !forbidden.Contains(parameter.Name!.ToLowerInvariant()), $"{name} takes {parameter.Name}.");
            if (parameter.GetCustomAttribute<FromBodyAttribute>() is null) continue;
            foreach (var property in parameter.ParameterType.GetProperties())
                Assert.False(forbidden.Contains(property.Name.ToLowerInvariant()), $"{name}: the body has {property.Name}.");
        }
    }

    [Fact]
    public void ProvincialRoutes_OfferNoExportOrBulkAction()
    {
        foreach (var template in ActionsOf(typeof(ProvincialController)).SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>()).Select(a => a.Template ?? ""))
            foreach (var word in new[] { "export", "bulk", "batch", "download", "csv" })
                Assert.DoesNotContain(word, template, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PermissionsThatHandOutPower_AreCentral_AndNeedAFreshSecondFactor()
    {
        foreach (var name in new[]
                 {
                     AdminPermissions.AssignmentsManage, AdminPermissions.JurisdictionChange, AdminPermissions.DecisionsReverse,
                     AdminPermissions.ProvidersRevoke, AdminPermissions.ReferralsResolve,
                 })
        {
            Assert.False(AdminPermissions.All[name].Provincial, name);
            Assert.Equal(MfaRequirement.Fresh, AdminPermissions.All[name].Mfa);
            Assert.DoesNotContain(name, AdminPermissions.ForProvinceAdmin);
        }
    }

    [Fact]
    public void RegionalAnswers_HaveNoContactFields()
    {
        string[] forbidden = ["phone", "email", "ipaddress", "reporterid", "reportername", "reporteruserid"];
        foreach (var type in typeof(IRegionalReader).Assembly.GetTypes()
                     .Where(t => t.Namespace == typeof(IRegionalReader).Namespace && t.Name.EndsWith("Dto", StringComparison.Ordinal)))
            foreach (var property in type.GetProperties())
                Assert.False(forbidden.Any(f => property.Name.Contains(f, StringComparison.OrdinalIgnoreCase)), $"{type.Name}.{property.Name}");
    }
}
