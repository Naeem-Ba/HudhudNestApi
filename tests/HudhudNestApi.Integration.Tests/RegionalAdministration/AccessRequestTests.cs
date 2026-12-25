using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using HudhudNestApi.Application.Auth.Interfaces;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;

namespace HudhudNestApi.Integration.Tests.RegionalAdministration;

/// <summary>Policy 1: first activation and recovery of the second factor need two central administrators and one permit.</summary>
public sealed class AccessRequestTests : RegionalTestBase
{
    private const string Dashboard = "/api/provincial/dashboard";
    private const string Requests = "/api/admin/regional/access-requests";
    private readonly RecordingAlerts _alerts = new();

    private sealed class RecordingAlerts : ISecurityAlertDispatcher
    {
        public List<SecurityAlertRequest> Sent { get; } = [];
        public void Enqueue(SecurityAlertRequest alert) { lock (Sent) Sent.Add(alert); }
    }

    protected override void Configure(IServiceCollection services)
    {
        services.RemoveAll<ISecurityAlertDispatcher>();
        services.AddSingleton<ISecurityAlertDispatcher>(_alerts);
    }

    private Task<AdministrativeAssignmentStatus> StatusAsync(Guid assignmentId) =>
        DbAsync(db => db.AdministrativeAssignments.Where(a => a.Id == assignmentId).Select(a => a.Status).SingleAsync());

    private Task<bool> EnrolledAsync(Guid userId) => DbAsync(db => db.Users.Where(u => u.Id == userId).Select(u => u.TwoFactorEnabled).SingleAsync());

    [Fact(DisplayName = "One administrator cannot give both approvals, and the person cannot give one")]
    public async Task TwoDifferentPeople_AreNeeded()
    {
        var user = await OwnerAsync();
        var request = await OkAsync(await OpenAccessAsync(await AssignAsync(user, Damascus)), HttpStatusCode.Created);
        Assert.False(request.GetProperty("canApprove").GetBoolean());
        await FailsAsync(await ApproveAccessAsync(request, Central.AccessToken), HttpStatusCode.Forbidden, "SECOND_APPROVER_REQUIRED");
        await FailsAsync(await ApproveAccessAsync(request, await TokenAsync(SecondCentral.Id, mfaAge: TimeSpan.FromMinutes(11))), HttpStatusCode.Forbidden, "ADMIN_MFA_STALE");
        Assert.Equal(HttpStatusCode.Forbidden, (await ApproveAccessAsync(request, await TokenAsync(user))).StatusCode);

        // The database refuses it as well, whatever the code does.
        var id = Id(request);
        foreach (var approver in new[] { Central.Id, user })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => DbAsync(db => db.Database.ExecuteSqlAsync(
                $"""UPDATE "AdministrativeAccessRequests" SET "ApprovedByUserId" = {approver} WHERE "Id" = {id}""")));
            Assert.Equal("CK_AccessRequest_TwoPeople", error.ConstraintName);
        }
    }

    [Fact(DisplayName = "An approver who shares an office with the person is refused")]
    public async Task RelatedApprover_IsRefused()
    {
        var user = await OwnerAsync();
        var office = await AgencyAsync(await OwnerAsync(), Homs);
        await Factory.JoinAgencyAsync(user, office);
        await Factory.JoinAgencyAsync(SecondCentral.Id, office);
        var request = await OkAsync(await OpenAccessAsync(await AssignAsync(user, Damascus)), HttpStatusCode.Created);
        await FailsAsync(await ApproveAccessAsync(request), HttpStatusCode.Forbidden, "CONFLICT_OF_INTEREST");
    }

    [Fact(DisplayName = "A first approval by somebody who is no longer a central administrator is worth nothing")]
    public async Task FirstApprover_MustStillBeCentral()
    {
        var request = await OkAsync(await OpenAccessAsync(await AssignAsync(await OwnerAsync(), Damascus)), HttpStatusCode.Created);
        await DbAsync(db => db.UserRoles.Where(r => r.UserId == Central.Id).ExecuteDeleteAsync());
        await FailsAsync(await ApproveAccessAsync(request), HttpStatusCode.Conflict, "ACCESS_REQUEST_STATE");
    }

    [Fact(DisplayName = "The permit works once, for its own person only, and its code is stored nowhere")]
    public async Task Permit_IsBoundAndSingleUse()
    {
        var (user, other) = (await OwnerAsync(), await OwnerAsync());
        var permit = await PermitAsync(await AssignAsync(user, Damascus));
        await PermitAsync(await AssignAsync(other, Homs));
        await FailsAsync(await EnrolWithPermitAsync(other, permit), HttpStatusCode.Conflict, "ENROLMENT_PERMIT_INVALID");

        var plain = permit.Replace("-", "");
        var stored = await DbAsync(async db => string.Join('\n', await db.AdministrativeDecisions.Select(d => d.NewState + d.PreviousState).ToListAsync())
            + string.Join('\n', await db.AdministrativeAccessRequests.Select(r => r.PermitHash).ToListAsync())
            + string.Join('\n', await db.AuditLogs.Select(a => a.NewValue).ToListAsync()));
        Assert.DoesNotContain(plain, stored);
        Assert.DoesNotContain(permit, stored);

        await OkAsync(await EnrolWithPermitAsync(user, permit.ToLowerInvariant())); // Typed without care for capitals.
        await EnrolAsync(user, enrolled: false);
        await FailsAsync(await EnrolWithPermitAsync(user, permit), HttpStatusCode.Conflict, "ENROLMENT_PERMIT_INVALID");
    }

    [Fact(DisplayName = "The permit ends after thirty minutes; a new request replaces the expired one")]
    public async Task Permit_Expires()
    {
        var user = await OwnerAsync();
        var assignment = await AssignAsync(user, Damascus);
        var permit = await PermitAsync(assignment);
        await FailsAsync(await OpenAccessAsync(assignment), HttpStatusCode.Conflict, "ACCESS_REQUEST_OPEN");
        Clock.Offset = TimeSpan.FromMinutes(31);
        await FailsAsync(await EnrolWithPermitAsync(user, permit), HttpStatusCode.Conflict, "ENROLMENT_PERMIT_INVALID");
        Assert.Equal(AdministrativeAssignmentStatus.Pending, await StatusAsync(Id(assignment)));
        var later = await TokenAsync(Central.Id, mfaAge: -Clock.Offset); // The second factor is given anew half an hour later.
        await OkAsync(await OpenAccessAsync(assignment, token: later), HttpStatusCode.Created);
    }

    [Fact(DisplayName = "Five wrong permits, also sent at once, end the request and leave a decision row")]
    public async Task GuessingThePermit_EndsIt()
    {
        var user = await OwnerAsync();
        var permit = await PermitAsync(await AssignAsync(user, Damascus));
        var token = await TokenAsync(user, mfa: false);
        await Task.WhenAll(Enumerable.Range(0, 5).Select(i => PostAsync("/api/auth/mfa/setup", new { permit = $"AAAA-BBBB-CCC{i}" }, token)));
        await FailsAsync(await EnrolWithPermitAsync(user, permit), HttpStatusCode.Conflict, "ENROLMENT_PERMIT_INVALID");
        var request = await DbAsync(db => db.AdministrativeAccessRequests.AsNoTracking().SingleAsync());
        Assert.Equal((AccessRequestStatus.Cancelled, 5, "PERMIT_ATTEMPTS"), (request.Status, request.FailedAttempts, request.EndReasonCode));
        Assert.Equal(1, await DbAsync(db => db.AdministrativeDecisions.CountAsync(d => d.Action == "access.cancel" && d.ActorRole == "System")));
    }

    [Fact(DisplayName = "Recovery: access ends at once, two people approve, a new device is registered, and the same assignment returns")]
    public async Task Recovery_EndToEnd()
    {
        var user = await Factory.SeedUserAsync("person", "User");
        var admin = await AppointAsync(user.Id, Damascus);
        await DbAsync(db => db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.EmailConfirmed, true)));
        var client = Factory.CreateClient();
        var login = await client.PostAsJsonAsync("/api/auth/login", new { email = user.Email, password = "StrongPass!123" });
        await OkAsync(login);
        await OkAsync(await GetAsync(Dashboard, admin.Token));
        _alerts.Sent.Clear();

        var request = await OkAsync(await OpenAccessAsync(await AssignmentAsync(admin.AssignmentId), "MfaRecovery"), HttpStatusCode.Created);
        Assert.Equal(AdministrativeAssignmentStatus.Suspended, await StatusAsync(admin.AssignmentId));
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(Dashboard, admin.Token)).StatusCode);
        Assert.False(await EnrolledAsync(user.Id));
        Assert.Equal(0, await DbAsync(db => db.RefreshTokens.CountAsync(t => t.UserId == user.Id && !t.IsRevoked)));
        Assert.NotEqual(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/refresh", new { })).StatusCode);

        // Neither the person nor one central administrator gets around the second approval.
        await FailsAsync(await PostAsync("/api/auth/mfa/setup", new { }, await TokenAsync(user.Id, mfa: false)), HttpStatusCode.Conflict, "ENROLMENT_PERMIT_INVALID");
        await FailsAsync(await PostAsync($"/api/admin/regional/assignments/{admin.AssignmentId}/reactivate",
            Command(await VersionOfAsync<AdministrativeAssignment>(admin.AssignmentId), "OTHER")), HttpStatusCode.Conflict, "ACCESS_REQUEST_OPEN");

        var permit = (await OkAsync(await ApproveAccessAsync(request))).GetProperty("permitCode").GetString()!;
        Assert.Equal(AdministrativeAssignmentStatus.Suspended, await StatusAsync(admin.AssignmentId));
        await OkAsync(await EnrolWithPermitAsync(user.Id, permit));
        Assert.Equal(AdministrativeAssignmentStatus.Active, await StatusAsync(admin.AssignmentId));
        await FailsAsync(await GetAsync(Dashboard, await TokenAsync(user.Id, mfa: false)), HttpStatusCode.Forbidden, "ADMIN_MFA_REQUIRED");
        await OkAsync(await GetAsync(Dashboard, await TokenAsync(user.Id)));
        Assert.Equal([SecurityAlertKind.AdminAccessSuspended, SecurityAlertKind.AdminAccessRestored], _alerts.Sent.Select(a => a.Kind));
        Assert.All(_alerts.Sent, a => Assert.Equal(user.Email, a.UserEmail));

        var last = await DbAsync(db => db.AdministrativeDecisions.AsNoTracking().OrderByDescending(d => d.Number).Take(3).ToListAsync());
        Assert.Equal(["access.complete", "access.approve", "access.request"], last.Select(d => d.Action));
        Assert.Contains(SecondCentral.Id.ToString(), last[0].NewState);
        await Assert.ThrowsAsync<PostgresException>(() => DbAsync(db => db.AdministrativeDecisions.Where(d => d.Id == last[0].Id).ExecuteDeleteAsync()));
    }

    [Fact(DisplayName = "A cancelled recovery leaves the access suspended; the next one still brings it back, a disciplinary suspension it does not")]
    public async Task CancelledRecovery_KeepsTheSuspension()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var request = await OkAsync(await OpenAccessAsync(await AssignmentAsync(admin.AssignmentId), "MfaRecovery"), HttpStatusCode.Created);
        await OkAsync(await PostAsync($"{Requests}/{Id(request)}/cancel", Command(Version(request), "MISTAKE")));
        Assert.Equal(AdministrativeAssignmentStatus.Suspended, await StatusAsync(admin.AssignmentId));
        await FailsAsync(await PostAsync($"/api/admin/regional/assignments/{admin.AssignmentId}/reactivate",
            Command(await VersionOfAsync<AdministrativeAssignment>(admin.AssignmentId), "OTHER")), HttpStatusCode.Conflict, "ASSIGNMENT_MFA_NOT_READY");
        await OkAsync(await EnrolWithPermitAsync(admin.Id, await PermitAsync(await AssignmentAsync(admin.AssignmentId), "MfaRecovery")));
        Assert.Equal(AdministrativeAssignmentStatus.Active, await StatusAsync(admin.AssignmentId));

        await OkAsync(await PostAsync($"/api/admin/regional/assignments/{admin.AssignmentId}/suspend",
            Command(await VersionOfAsync<AdministrativeAssignment>(admin.AssignmentId), "INCIDENT")));
        await OkAsync(await EnrolWithPermitAsync(admin.Id, await PermitAsync(await AssignmentAsync(admin.AssignmentId), "MfaRecovery")));
        Assert.Equal(AdministrativeAssignmentStatus.Suspended, await StatusAsync(admin.AssignmentId));
    }

    [Fact(DisplayName = "Revoking the assignment kills an issued permit")]
    public async Task Revocation_EndsThePermit()
    {
        var user = await OwnerAsync();
        var assignment = await AssignAsync(user, Damascus);
        var permit = await PermitAsync(assignment);
        await OkAsync(await PostAsync($"/api/admin/regional/assignments/{Id(assignment)}/revoke", Command(Version(assignment), "OTHER")));
        // The role is gone with the assignment, so the page itself is closed now.
        Assert.Equal(HttpStatusCode.Forbidden, (await EnrolWithPermitAsync(user, permit)).StatusCode);
        Assert.False(await EnrolledAsync(user));
    }

    [Fact(DisplayName = "Repeating the second approval does not show the code again; two at once issue one permit")]
    public async Task Approval_IsIssuedOnce()
    {
        var request = await OkAsync(await OpenAccessAsync(await AssignAsync(await OwnerAsync(), Damascus)), HttpStatusCode.Created);
        var third = await CentralAdminAsync();
        var key = Guid.NewGuid();
        var answers = await Task.WhenAll(ApproveAccessAsync(request, key: key), ApproveAccessAsync(request, third.AccessToken));
        Assert.Single(answers, a => a.StatusCode == HttpStatusCode.OK);
        if (answers[0].StatusCode != HttpStatusCode.OK) return;
        var repeated = await OkAsync(await ApproveAccessAsync(request, key: key));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, repeated.GetProperty("permitCode").ValueKind);
    }

    [Fact(DisplayName = "The list shows both approvals, only to central administrators, and never a code")]
    public async Task TheList_ShowsWhoApproved()
    {
        var user = await OwnerAsync();
        await PermitAsync(await AssignAsync(user, Damascus));
        var page = await GetAsync(Requests);
        var row = Assert.Single((await OkAsync(page)).GetProperty("items").EnumerateArray());
        Assert.Equal("Approved", row.GetProperty("status").GetString());
        Assert.Equal("CALL-77", row.GetProperty("secondReference").GetString());
        Assert.DoesNotContain("permitHash", await page.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(Requests, await TokenAsync(user))).StatusCode);
    }
}
