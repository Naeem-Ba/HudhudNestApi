using System.Net;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence.Configurations;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.RegionalAdministration;

/// <summary>Section 20, DB-01..DB-06 and the assignment half of Security.</summary>
public sealed class AssignmentTests : RegionalTestBase
{
    private const string Assignments = "/api/admin/regional/assignments";

    private Task<int> ActiveAsync(int governorate) => DbAsync(db => db.AdministrativeAssignments
        .CountAsync(a => a.GovernorateId == governorate && a.Status == AdministrativeAssignmentStatus.Active));

    private Task<bool> HasRoleAsync(Guid userId) => DbAsync(db => db.UserRoles.AnyAsync(r => r.UserId == userId
        && db.Roles.Any(x => x.Id == r.RoleId && x.Name == RoleNames.ProvinceAdmin)));

    private async Task<System.Text.Json.JsonElement> PendingAsync(int governorate)
    {
        var user = await Factory.SeedUserAsync("candidate", "User");
        return await AssignAsync(user.Id, governorate);
    }

    [Fact(DisplayName = "DB-01: PostgreSQL itself refuses a second active administrator, without any C# check in the way")]
    public async Task SecondActiveRow_IsRefusedByTheIndex()
    {
        var (first, second) = (await OwnerAsync(), await OwnerAsync());
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => DbAsync(async db =>
        {
            foreach (var user in new[] { first, second })
            {
                var row = AdministrativeAssignment.Create(user, Damascus, Central.Id, null, [], false, DateTime.UtcNow);
                row.Activate(DateTime.UtcNow);
                db.AdministrativeAssignments.Add(row);
            }
            return await db.SaveChangesAsync();
        }));

        var pg = Assert.IsType<PostgresException>(error.InnerException);
        Assert.Equal("23505", pg.SqlState);
        Assert.Equal(AdministrationSchema.ActivePerGovernorateIndex, pg.ConstraintName);
    }

    [Fact(DisplayName = "One person cannot hold two open assignments, in the database too")]
    public async Task SecondOpenAssignmentOfAPerson_IsRefused()
    {
        var user = await OwnerAsync();
        await AssignAsync(user, Damascus);
        await FailsAsync(await PostAsync(Assignments, new { userId = user, governorateId = Homs, reason = Reason }), HttpStatusCode.Conflict, "USER_ALREADY_ASSIGNED");

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => DbAsync(db =>
        {
            db.AdministrativeAssignments.Add(AdministrativeAssignment.Create(user, Homs, Central.Id, null, [], false, DateTime.UtcNow));
            return db.SaveChangesAsync();
        }));
        Assert.Equal(AdministrationSchema.OpenPerUserIndex, ((PostgresException)error.InnerException!).ConstraintName);
    }

    [Fact(DisplayName = "DB-02: each governorate has its own administrator")]
    public async Task DifferentGovernorates_DoNotBlockEachOther()
    {
        await ProvinceAdminAsync(Damascus);
        await ProvinceAdminAsync(Homs);
        Assert.Equal(1, await ActiveAsync(Damascus));
        Assert.Equal(1, await ActiveAsync(Homs));
    }

    [Fact(DisplayName = "DB-03: of many simultaneous activations exactly one wins, with exactly one decision")]
    public async Task ConcurrentActivations_OneWins()
    {
        var pending = new List<System.Text.Json.JsonElement>();
        for (var i = 0; i < 12; i++) pending.Add(await PendingAsync(Damascus));

        var permits = new List<string>();
        foreach (var p in pending) permits.Add(await PermitAsync(p));
        var answers = await Task.WhenAll(pending.Zip(permits, (p, permit) => EnrolWithPermitAsync(p.GetProperty("userId").GetGuid(), permit)));

        Assert.Equal(1, answers.Count(a => a.StatusCode == HttpStatusCode.OK));
        Assert.Equal(11, answers.Count(a => a.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1, await ActiveAsync(Damascus));
        Assert.Equal(1, await DbAsync(db => db.AdministrativeDecisions.CountAsync(d => d.Action == "access.complete")));
    }

    [Fact(DisplayName = "DB-03: the unique index alone still leaves one winner when the advisory lock is not taken")]
    public async Task ConcurrentActivations_WithoutTheLock_OneWins()
    {
        var pending = new List<Guid>();
        for (var i = 0; i < 12; i++) pending.Add(Id(await PendingAsync(Damascus)));

        var won = await Task.WhenAll(pending.Select(id => DbAsync(async db =>
        {
            var row = await db.AdministrativeAssignments.SingleAsync(a => a.Id == id);
            row.Activate(DateTime.UtcNow);
            try { await db.SaveChangesAsync(); return true; }
            catch (DbUpdateException) { return false; }
        })));

        Assert.Equal(1, won.Count(w => w));
        Assert.Equal(1, await ActiveAsync(Damascus));
    }

    [Fact(DisplayName = "DB-04: two simultaneous transfers from one administrator: one succeeds, never zero or two active")]
    public async Task ConcurrentTransfers_OneWins()
    {
        for (var round = 0; round < 5; round++)
        {
            var governorate = round % 2 == 0 ? Homs : Aleppo;
            var before = await DbAsync(db => db.AdministrativeAssignments
                .Where(a => a.GovernorateId == governorate && a.Status == AdministrativeAssignmentStatus.Active).Select(a => (Guid?)a.Id).SingleOrDefaultAsync())
                ?? (await ProvinceAdminAsync(governorate)).AssignmentId;
            var (a, b) = (await PendingAsync(governorate), await PendingAsync(governorate));

            var permits = new[] { await PermitAsync(a, replaces: before), await PermitAsync(b, replaces: before) };
            var answers = await Task.WhenAll(new[] { a, b }.Zip(permits, (p, permit) => EnrolWithPermitAsync(p.GetProperty("userId").GetGuid(), permit)));

            Assert.Single(answers, x => x.StatusCode == HttpStatusCode.OK);
            await FailsAsync(answers.Single(x => x.StatusCode != HttpStatusCode.OK), HttpStatusCode.Conflict, "ASSIGNMENT_CHANGED");
            Assert.Equal(1, await ActiveAsync(governorate));
            foreach (var p in new[] { a, b }) // Leave no open assignment behind for the next round.
                if (await DbAsync(db => db.AdministrativeAssignments.AnyAsync(x => x.Id == Id(p) && x.Status == AdministrativeAssignmentStatus.Pending)))
                    await OkAsync(await PostAsync($"{Assignments}/{Id(p)}/revoke", Command(Version(p), "OTHER")));
        }
    }

    [Fact(DisplayName = "DB-05: assign, transfer, revoke: every row stays with its times, and the role follows")]
    public async Task HistoryIsKept()
    {
        var first = await ProvinceAdminAsync(Damascus);
        var next = await PendingAsync(Damascus);
        await FailsAsync(await OpenAccessAsync(next), HttpStatusCode.Conflict, "GOVERNORATE_ALREADY_ASSIGNED");
        var active = await ActivateAsync(next, replaces: first.AssignmentId);
        await OkAsync(await PostAsync($"{Assignments}/{Id(next)}/revoke", Command(Version(active), "RESIGNATION")));

        var rows = await DbAsync(db => db.AdministrativeAssignments.AsNoTracking().OrderBy(a => a.CreatedAt).ToListAsync());
        Assert.Equal([AdministrativeAssignmentStatus.Replaced, AdministrativeAssignmentStatus.Revoked], rows.Select(r => r.Status));
        Assert.Equal(Id(next), rows[0].ReplacedByAssignmentId);
        Assert.All(rows, r => { Assert.NotNull(r.ActivatedAt); Assert.NotNull(r.EndedAt); });
        Assert.Equal("RESIGNATION", rows[1].EndReasonCode);
        Assert.False(await HasRoleAsync(first.Id));
        Assert.False(await HasRoleAsync(rows[1].UserId));

        // An ended assignment has no way back.
        var version = await VersionOfAsync<AdministrativeAssignment>(first.AssignmentId);
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync($"{Assignments}/{first.AssignmentId}/reactivate", Command(version, "OTHER"))).StatusCode);

        var actions = await DbAsync(db => db.AdministrativeDecisions.OrderBy(d => d.Number).Select(d => d.Action).ToListAsync());
        Assert.Equal(["assignments.create", "access.request", "access.approve", "access.complete",
            "assignments.create", "access.request", "access.approve", "assignments.replace", "access.complete", "assignments.revoke"], actions);
    }

    [Fact(DisplayName = "DB-06: a failure in the middle of a transfer leaves the old administrator exactly as they were")]
    public async Task FailedTransfer_ChangesNothing()
    {
        var first = await ProvinceAdminAsync(Damascus);
        var next = await PendingAsync(Damascus);
        var person = next.GetProperty("userId").GetGuid();
        var permit = await PermitAsync(next, replaces: first.AssignmentId);
        // The second half of the transfer cannot be stored: its decision row is refused by the database.
        await DbAsync(db => db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE "AdministrativeDecisions" ADD CONSTRAINT "CK_Test_Fault" CHECK ("Action" <> 'access.complete') NOT VALID
            """));
        try
        {
            Assert.Equal(HttpStatusCode.InternalServerError, (await EnrolWithPermitAsync(person, permit)).StatusCode);
        }
        finally
        {
            await DbAsync(db => db.Database.ExecuteSqlRawAsync("""ALTER TABLE "AdministrativeDecisions" DROP CONSTRAINT "CK_Test_Fault" """));
        }

        Assert.True(await HasRoleAsync(first.Id));
        await OkAsync(await GetAsync("/api/provincial/dashboard", first.Token)); // Role, stamp and assignment all still valid.
        Assert.Equal(AdministrativeAssignmentStatus.Pending,
            await DbAsync(db => db.AdministrativeAssignments.Where(a => a.Id == Id(next)).Select(a => a.Status).SingleAsync()));
        Assert.False(await DbAsync(db => db.Users.Where(u => u.Id == person).Select(u => u.TwoFactorEnabled).SingleAsync()));
        await OkAsync(await EnrolWithPermitAsync(person, permit)); // The permit was not used up by the failure.
        Assert.False(await HasRoleAsync(first.Id));
    }

    [Fact(DisplayName = "A suspended administrator loses access at once and gets it back; the governorate stays theirs")]
    public async Task SuspendAndReactivate()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var version = await VersionOfAsync<AdministrativeAssignment>(admin.AssignmentId);
        var suspended = await OkAsync(await PostAsync($"{Assignments}/{admin.AssignmentId}/suspend", Command(version, "INCIDENT")));
        // The old token dies with the security stamp; a new one meets the suspended assignment.
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync("/api/provincial/dashboard", admin.Token)).StatusCode);
        await FailsAsync(await GetAsync("/api/provincial/dashboard", await TokenAsync(admin.Id)), HttpStatusCode.Forbidden, "ASSIGNMENT_SUSPENDED");

        // A version from before the suspension is refused.
        await FailsAsync(await PostAsync($"{Assignments}/{admin.AssignmentId}/reactivate", Command(version, "OTHER")), HttpStatusCode.Conflict, "ASSIGNMENT_CHANGED");
        await OkAsync(await PostAsync($"{Assignments}/{admin.AssignmentId}/reactivate", Command(Version(suspended), "OTHER")));
        await OkAsync(await GetAsync("/api/provincial/dashboard", await TokenAsync(admin.Id)));
    }

    [Fact(DisplayName = "An expired assignment grants nothing from the moment it expires")]
    public async Task ExpiredAssignment_IsRefused()
    {
        var user = await Factory.SeedUserAsync("temporary", "User");
        var created = await OkAsync(await PostAsync(Assignments, new { userId = user.Id, governorateId = Damascus, reason = Reason, expiresAt = DateTimeOffset.UtcNow.AddHours(2) }), HttpStatusCode.Created);
        await ActivateAsync(created);
        var token = await TokenAsync(user.Id);
        await OkAsync(await GetAsync("/api/provincial/listings", token));
        Clock.Offset = TimeSpan.FromHours(3);
        await FailsAsync(await GetAsync("/api/provincial/listings", token), HttpStatusCode.Forbidden, "ASSIGNMENT_INACTIVE");
    }

    [Fact(DisplayName = "SEC-03/SEC-04: no way to the role except an assignment made by somebody else")]
    public async Task TheRoleHasOneDoor()
    {
        var user = await OwnerAsync();
        await FailsAsync(await PostAsync($"/api/admin/users/{user}/roles/ProvinceAdmin", new { }), HttpStatusCode.Conflict, "USE_REGIONAL_ASSIGNMENT");
        await FailsAsync(await SendAsync(HttpMethod.Put, $"/api/admin/users/{user}/role", new { role = "ProvinceAdmin" }, Central.AccessToken),
            HttpStatusCode.Conflict, "USE_REGIONAL_ASSIGNMENT");
        Assert.False(await HasRoleAsync(user));
        await FailsAsync(await PostAsync(Assignments, new { userId = Central.Id, governorateId = Damascus, reason = Reason }), HttpStatusCode.Conflict, "ASSIGNEE_NOT_ELIGIBLE");

        // A central administrator cannot also be a provincial one.
        var other = await CentralAdminAsync();
        await FailsAsync(await PostAsync(Assignments, new { userId = other.Id, governorateId = Damascus, reason = Reason }), HttpStatusCode.Conflict, "ASSIGNEE_NOT_ELIGIBLE");

        // And with an open assignment the general endpoints cannot remove the role, add Admin or disable the account.
        var admin = await ProvinceAdminAsync(Damascus);
        await FailsAsync(await PostAsync($"/api/admin/users/{admin.Id}/roles/Admin", new { }), HttpStatusCode.Conflict, "USER_HAS_OPEN_ASSIGNMENT");
        await FailsAsync(await SendAsync(HttpMethod.Put, $"/api/admin/users/{admin.Id}/role", new { role = "User" }, Central.AccessToken), HttpStatusCode.Conflict, "USER_HAS_OPEN_ASSIGNMENT");
        Assert.Equal(HttpStatusCode.Conflict, (await SendAsync(HttpMethod.Delete, $"/api/admin/users/{admin.Id}/roles/ProvinceAdmin", null, Central.AccessToken)).StatusCode);
        await FailsAsync(await SendAsync(HttpMethod.Delete, $"/api/admin/users/{admin.Id}", null, Central.AccessToken), HttpStatusCode.Conflict, "USER_HAS_OPEN_ASSIGNMENT");
        Assert.True(await HasRoleAsync(admin.Id));
    }

    [Fact(DisplayName = "The server finds the candidate's local interests; the client's flag only acknowledges them")]
    public async Task LocalInterests_AreDetectedAndRecorded()
    {
        var owner = await OwnerAsync();
        await PropertyAsync(owner, Damascus);
        var candidate = await OkAsync(await GetAsync($"{Assignments}/candidate?userId={owner}&governorateId={Damascus}"));
        Assert.Contains("LISTING_OWNER", candidate.GetProperty("localInterests").EnumerateArray().Select(x => x.GetString()));

        await FailsAsync(await PostAsync(Assignments, new { userId = owner, governorateId = Damascus, reason = Reason }), HttpStatusCode.Conflict, "INTERESTS_NOT_ACKNOWLEDGED");
        await AssignAsync(owner, Damascus);
        var stored = await DbAsync(db => db.AdministrativeAssignments.AsNoTracking().SingleAsync(a => a.UserId == owner));
        Assert.Equal("LISTING_OWNER", stored.DetectedInterests);
        Assert.True(stored.InterestsAcknowledged);

        // Claiming an acknowledgement when there is nothing to acknowledge records nothing.
        var clean = await OwnerAsync();
        await AssignAsync(clean, Homs, acknowledged: true);
        Assert.False(await DbAsync(db => db.AdministrativeAssignments.Where(a => a.UserId == clean).Select(a => a.InterestsAcknowledged).SingleAsync()));
    }

    [Fact(DisplayName = "MF-02 and the feature switch: no activation without a second factor or while the feature is off")]
    public async Task ActivationNeedsTheSecondFactor()
    {
        var user = await OwnerAsync();
        var created = await AssignAsync(user, Damascus);
        // The old one-person endpoint is gone, and a suspended administrator without a factor cannot simply be brought back.
        Assert.Equal(HttpStatusCode.NotFound, (await PostAsync($"{Assignments}/{Id(created)}/activate", new { expectedVersion = Version(created), reason = Reason })).StatusCode);
        var admin = await ProvinceAdminAsync(Homs);
        var suspended = await OkAsync(await PostAsync($"{Assignments}/{admin.AssignmentId}/suspend",
            Command(await VersionOfAsync<AdministrativeAssignment>(admin.AssignmentId), "INCIDENT")));
        await EnrolAsync(admin.Id, enrolled: false);
        await FailsAsync(await PostAsync($"{Assignments}/{admin.AssignmentId}/reactivate", Command(Version(suspended), "OTHER")),
            HttpStatusCode.Conflict, "ASSIGNMENT_MFA_NOT_READY");
    }

    [Fact(DisplayName = "Policy 2: the owner of an office does not administer its governorate, by any order of events")]
    public async Task LocalOfficeOwner_IsNotAppointed()
    {
        var owner = await OwnerAsync();
        var office = await AgencyAsync(owner, Damascus);
        var candidate = await OkAsync(await GetAsync($"{Assignments}/candidate?userId={owner}&governorateId={Damascus}"));
        Assert.Equal("OWNS_LOCAL_OFFICE", candidate.GetProperty("notEligibleReason").GetString());
        await FailsAsync(await PostAsync(Assignments, new { userId = owner, governorateId = Damascus, reason = Reason, localInterestAcknowledged = true }),
            HttpStatusCode.Conflict, "ASSIGNEE_NOT_ELIGIBLE");

        // Another governorate is allowed. While that assignment is open, the office cannot move there and no other can start there.
        var admin = await AppointAsync(owner, Homs);
        await FailsAsync(await PostAsync($"/api/admin/regional/jurisdiction/Agency/{office}/relocate", new
        {
            expectedVersion = await VersionOfAsync<Domain.Agencies.Entities.Agency>(office),
            governorateId = Homs,
            evidence = "OwnerDocument",
            reasonCode = "OTHER",
            reason = Reason,
        }), HttpStatusCode.Conflict, "ADMINISTRATOR_OWNS_LOCAL_OFFICE");
        await Assert.ThrowsAsync<Application.Common.Exceptions.ConflictException>(() => AgencyAsync(owner, Homs));

        // And if both changes slipped past each other, the next request notices.
        await OkAsync(await GetAsync("/api/provincial/dashboard", admin.Token));
        await DbAsync(db => db.Agencies.Where(a => a.Id == office).ExecuteUpdateAsync(s => s.SetProperty(a => a.GovernorateId, Homs)));
        await FailsAsync(await GetAsync("/api/provincial/dashboard", admin.Token), HttpStatusCode.Forbidden, "ADMINISTRATOR_OWNS_LOCAL_OFFICE");
    }

    [Fact(DisplayName = "Repeating an assignment command with its key changes nothing and answers the same assignment")]
    public async Task AssignmentCommands_AreIdempotent()
    {
        var user = await OwnerAsync();
        var key = Guid.NewGuid();
        var body = new { userId = user, governorateId = Damascus, reason = Reason, localInterestAcknowledged = false };
        var first = await OkAsync(await PostAsync(Assignments, body, key: key), HttpStatusCode.Created);
        var second = await OkAsync(await PostAsync(Assignments, body, key: key), HttpStatusCode.Created);
        Assert.Equal(Id(first), Id(second));
        await FailsAsync(await PostAsync(Assignments, new { userId = user, governorateId = Homs, reason = Reason, localInterestAcknowledged = false }, key: key),
            HttpStatusCode.Conflict, "IDEMPOTENCY_KEY_REUSED");
    }
}
