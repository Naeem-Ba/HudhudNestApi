using System.Net;
using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Domain.Audit.Constants;

namespace HudhudNestApi.Integration.Tests.RegionalAdministration;

/// <summary>The Admin role with <c>RegionalAdministration:AdminRoleSecondApprovalRequired</c> on, and everything else off.</summary>
public sealed class AdminRoleApprovalTests : RegionalTestBase
{
    private const string Waiting = "ADMIN_ROLE_AWAITS_SECOND_APPROVAL";

    protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        ["RegionalAdministration:AdminRoleSecondApprovalRequired"] = "true",
    };

    private async Task<Guid> PersonAsync() => (await Factory.SeedUserAsync("candidate", "User")).Id;

    private Task<HttpResponseMessage> GrantAsync(Guid userId, string token, bool replaceRoles = false) => replaceRoles
        ? SendAsync(HttpMethod.Put, $"/api/admin/users/{userId}/role", new { role = "Admin" }, token)
        : PostAsync($"/api/admin/users/{userId}/roles/Admin", new { }, token);

    private Task<bool> IsAdminAsync(Guid userId) => DbAsync(db =>
        db.UserRoles.AnyAsync(r => r.UserId == userId && db.Roles.Any(x => x.Id == r.RoleId && x.Name == "Admin")));

    private Task<int> AgeAuditAsync(Guid userId, int days)
    {
        var id = userId.ToString();
        return DbAsync(db => db.AuditLogs.Where(l => l.NewValue!.Contains(id))
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.Timestamp, l => l.Timestamp.AddDays(-days))));
    }

    [Theory(DisplayName = "One administrator only asks for the role, however often; a second one grants it")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SecondAdministrator_Grants(bool replaceRoles)
    {
        var person = await PersonAsync();
        await FailsAsync(await GrantAsync(person, Central.AccessToken, replaceRoles), HttpStatusCode.Conflict, Waiting);
        await FailsAsync(await GrantAsync(person, Central.AccessToken, !replaceRoles), HttpStatusCode.Conflict, Waiting);
        Assert.False(await IsAdminAsync(person));
        Assert.Equal(1, await DbAsync(db => db.AuditLogs.CountAsync(l => l.Action == AuditActions.AdminRoleRequested && l.UserId == Central.Id)));

        await OkAsync(await GrantAsync(person, SecondCentral.AccessToken, replaceRoles));
        Assert.True(await IsAdminAsync(person));
    }

    [Fact(DisplayName = "Two administrators at the same moment are one request and one approval")]
    public async Task SimultaneousCalls_GrantOnce()
    {
        var person = await PersonAsync();
        var answers = await Task.WhenAll(GrantAsync(person, Central.AccessToken), GrantAsync(person, SecondCentral.AccessToken));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], answers.Select(a => a.StatusCode).Order());
        Assert.True(await IsAdminAsync(person));
    }

    [Fact(DisplayName = "A request runs out after three days")]
    public async Task OldRequest_DoesNotCount()
    {
        var person = await PersonAsync();
        await FailsAsync(await GrantAsync(person, Central.AccessToken), HttpStatusCode.Conflict, Waiting);
        await AgeAuditAsync(person, 4);
        await FailsAsync(await GrantAsync(person, SecondCentral.AccessToken), HttpStatusCode.Conflict, Waiting);
        Assert.False(await IsAdminAsync(person));
    }

    [Fact(DisplayName = "A used request does not bring the role back after it was taken away")]
    public async Task UsedRequest_DoesNotCountAgain()
    {
        var person = await PersonAsync();
        await FailsAsync(await GrantAsync(person, Central.AccessToken), HttpStatusCode.Conflict, Waiting);
        await OkAsync(await GrantAsync(person, SecondCentral.AccessToken));
        await OkAsync(await SendAsync(HttpMethod.Delete, $"/api/admin/users/{person}/roles/Admin", new { }, SecondCentral.AccessToken));

        await FailsAsync(await GrantAsync(person, SecondCentral.AccessToken), HttpStatusCode.Conflict, Waiting);
        Assert.False(await IsAdminAsync(person));
    }

    [Fact(DisplayName = "A request of somebody who is no longer an administrator does not count")]
    public async Task FormerAdministratorsRequest_DoesNotCount()
    {
        var person = await PersonAsync();
        await FailsAsync(await GrantAsync(person, SecondCentral.AccessToken), HttpStatusCode.Conflict, Waiting);
        await OkAsync(await SendAsync(HttpMethod.Delete, $"/api/admin/users/{SecondCentral.Id}/roles/Admin", new { }, Central.AccessToken));

        await FailsAsync(await GrantAsync(person, Central.AccessToken), HttpStatusCode.Conflict, Waiting);
        Assert.False(await IsAdminAsync(person));
    }

    [Fact(DisplayName = "A new administrator does not approve another one in the first seven days")]
    public async Task NewAdministrator_IsNoApprover()
    {
        var helper = await PersonAsync();
        await FailsAsync(await GrantAsync(helper, Central.AccessToken), HttpStatusCode.Conflict, Waiting);
        await OkAsync(await GrantAsync(helper, SecondCentral.AccessToken));
        await EnrolAsync(helper);

        var person = await PersonAsync();
        await FailsAsync(await GrantAsync(person, Central.AccessToken), HttpStatusCode.Conflict, Waiting);
        await FailsAsync(await GrantAsync(person, await TokenAsync(helper)), HttpStatusCode.Conflict, "APPROVER_TOO_NEW");
        Assert.False(await IsAdminAsync(person));

        await AgeAuditAsync(helper, 8);
        await OkAsync(await GrantAsync(person, await TokenAsync(helper)));
    }

    [Fact(DisplayName = "Other roles still take one administrator")]
    public async Task OtherRoles_AreUnchanged()
    {
        var person = await PersonAsync();
        await OkAsync(await PostAsync($"/api/admin/users/{person}/roles/Agent", new { }));
    }
}
