using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Leads;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Leads;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.Leads;

/// <summary>
/// The visitor-facing submit and the distribution rule, over real HTTP and PostgreSQL: no account needed, one main record,
/// only eligible offices, one notice per office, no duplicates.
/// </summary>
public sealed class PublicLeadDistributionTests : LeadTestBase
{
    [Fact]
    public async Task AnonymousVisitor_CanSendABuyRequest_WithoutAnyAccount()
    {
        var office = await MakeOfficeAsync("a1", GovA, DistrictA1);

        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));

        Assert.Matches("^HN-[2-9A-HJ-NP-Z]{8}$", reference);
        Assert.Equal(1, await LeadCountAsync());
        Assert.Contains(office.AgencyId, await AssignedAgenciesAsync(reference));

        var lead = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PublicLeads.AsNoTracking().SingleAsync());
        Assert.StartsWith("+963", lead.PhoneE164);
        Assert.Null(lead.UserId);
        Assert.True(lead.PrivacyConsentAt > DateTime.UtcNow.AddMinutes(-1));
        Assert.Equal(LeadStatus.Distributed, lead.Status);
    }

    [Fact]
    public async Task PublicResponse_CarriesOnlyTheReference()
    {
        await MakeOfficeAsync("a1", GovA);
        var response = await Anonymous.PostAsJsonAsync("/api/public-leads", Lead(NewKey(), NewPhone(), "Rent", GovA));
        var json = await Json(response, HttpStatusCode.Created);

        // The reference, the duplicate flag and (since tracking exists) the one-time tracking code. Nothing about the request or the offices.
        // This host has no tracking key, so the code is null; LeadTrackingTests covers the issued code.
        Assert.Equal(["duplicate", "referenceCode", "trackingCode"], json.EnumerateObject().Select(p => p.Name).Order().ToArray());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, json.GetProperty("trackingCode").ValueKind);
    }

    [Fact]
    public async Task SameForm_SentTwice_CreatesOneLead_AndSecondAnswerIsTheSameReference()
    {
        await MakeOfficeAsync("a1", GovA);
        var key = NewKey();
        var phone = NewPhone();

        var first = await SubmitAsync(Lead(key, phone, "Buy", GovA));
        var second = await SubmitAsync(Lead(key, phone, "Buy", GovA), HttpStatusCode.OK);

        Assert.Equal(first, second);
        Assert.Equal(1, await LeadCountAsync());
        Assert.Equal(1, await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments.CountAsync()));
    }

    [Fact]
    public async Task ParallelDoubleClick_StillCreatesOneLead()
    {
        await MakeOfficeAsync("a1", GovA);
        var key = NewKey();
        var phone = NewPhone();

        var results = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(_ => Anonymous.PostAsJsonAsync("/api/public-leads", Lead(key, phone, "Buy", GovA))));

        Assert.All(results, r => Assert.True(r.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK, r.StatusCode.ToString()));
        Assert.Equal(1, await LeadCountAsync());
        Assert.Equal(1, await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments.CountAsync()));
    }

    [Fact]
    public async Task SamePhoneKindAndPlace_WithAnotherKey_ReturnsTheFirstLead_NotANewOne()
    {
        await MakeOfficeAsync("a1", GovA);
        var phone = NewPhone();

        var first = await SubmitAsync(Lead(NewKey(), phone, "Buy", GovA));
        var second = await SubmitAsync(Lead(NewKey(), phone, "Buy", GovA), HttpStatusCode.OK);

        Assert.Equal(first, second);
        Assert.Equal(1, await LeadCountAsync());

        // A different kind is a different request.
        await SubmitAsync(Lead(NewKey(), phone, "Rent", GovA));
        Assert.Equal(2, await LeadCountAsync());
    }

    [Fact]
    public async Task OnlyEligibleOffices_ReceiveTheLead()
    {
        var sameDistrict = await MakeOfficeAsync("district", GovA, DistrictA1);
        var sameGov = await MakeOfficeAsync("gov", GovA);
        var otherGov = await MakeOfficeAsync("other", GovB);
        var inactive = await MakeOfficeAsync("inactive", GovA, DistrictA1, active: false);
        var noPlan = await MakeOfficeAsync("noplan", GovA, DistrictA1, withPlan: false);
        var rentOnly = await MakeOfficeAsync("rentonly", GovA, DistrictA1, acceptsBuy: false);
        var blocked = await MakeOfficeAsync("blocked", GovA, DistrictA1);
        (await Admin.PostAsJsonAsync($"/api/admin/leads/offices/{blocked.AgencyId}/block", new { reason = "complaints" })).EnsureSuccessStatusCode();

        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));
        var assigned = await AssignedAgenciesAsync(reference);

        Assert.Contains(sameDistrict.AgencyId, assigned);
        Assert.Contains(sameGov.AgencyId, assigned);
        Assert.DoesNotContain(otherGov.AgencyId, assigned);
        Assert.DoesNotContain(inactive.AgencyId, assigned);
        Assert.DoesNotContain(noPlan.AgencyId, assigned);
        Assert.DoesNotContain(rentOnly.AgencyId, assigned);
        Assert.DoesNotContain(blocked.AgencyId, assigned);

        // The same place for a rent request: the buy-refusing office is now eligible.
        var rent = await SubmitAsync(Lead(NewKey(), NewPhone(), "Rent", GovA, DistrictA1));
        Assert.Contains(rentOnly.AgencyId, await AssignedAgenciesAsync(rent));
    }

    [Fact]
    public async Task Offices_AreOrderedByMatchLevel_AndCappedAtTheMaximum()
    {
        var districtMatches = new List<Office>();
        for (var i = 0; i < 3; i++) districtMatches.Add(await MakeOfficeAsync($"d{i}", GovA, DistrictA1));
        var govMatches = new List<Office>();
        for (var i = 0; i < 4; i++) govMatches.Add(await MakeOfficeAsync($"g{i}", GovA, DistrictA2));

        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));

        var rows = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments.AsNoTracking()
            .OrderBy(a => a.Rank).ToListAsync());
        Assert.Equal(5, rows.Count);
        Assert.All(rows.Take(3), r => Assert.Equal(LeadMatchLevel.District, r.MatchLevel));
        Assert.All(rows.Skip(3), r => Assert.Equal(LeadMatchLevel.Governorate, r.MatchLevel));
        Assert.Equal(districtMatches.Select(o => o.AgencyId).Order(), rows.Take(3).Select(r => r.AgencyId).Order());
        Assert.Equal(rows.Count, rows.Select(r => r.AgencyId).Distinct().Count());
    }

    [Fact]
    public async Task OfficeCoverageArea_MakesAnOfficeEligibleForThatDistrict()
    {
        var office = await MakeOfficeAsync("far", GovB);
        var before = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));
        Assert.DoesNotContain(office.AgencyId, await AssignedAgenciesAsync(before));

        var add = await As(office.Owner).PostAsJsonAsync("/api/office-leads/coverage", new { governorateId = GovA, districtId = DistrictA1 });
        await Json(add, HttpStatusCode.Created);
        var duplicate = await As(office.Owner).PostAsJsonAsync("/api/office-leads/coverage", new { governorateId = GovA, districtId = DistrictA1 });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var after = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));
        Assert.Contains(office.AgencyId, await AssignedAgenciesAsync(after));
    }

    [Fact]
    public async Task ARemovedCoverageArea_CanBeAddedAgain_AndStopsMatchingWhileRemoved()
    {
        var office = await MakeOfficeAsync("readd", GovB);
        var created = await Json(await As(office.Owner).PostAsJsonAsync("/api/office-leads/coverage", new { governorateId = GovA, districtId = DistrictA1 }), HttpStatusCode.Created);
        var areaId = created.GetProperty("id").GetGuid();

        var remove = await As(office.Owner).DeleteAsync($"/api/office-leads/coverage/{areaId}");
        Assert.Equal(HttpStatusCode.NoContent, remove.StatusCode);
        var whileRemoved = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));
        Assert.DoesNotContain(office.AgencyId, await AssignedAgenciesAsync(whileRemoved));

        // The unique index only covers live rows, so the same area can come back.
        await Json(await As(office.Owner).PostAsJsonAsync("/api/office-leads/coverage", new { governorateId = GovA, districtId = DistrictA1 }), HttpStatusCode.Created);
        var afterReadd = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));
        Assert.Contains(office.AgencyId, await AssignedAgenciesAsync(afterReadd));
    }

    [Fact]
    public async Task LeadFromAnOfficeListing_GoesToThatOfficeOnly()
    {
        var listingOffice = await MakeOfficeAsync("listing", GovA, DistrictA2);
        await MakeOfficeAsync("neighbour", GovA, DistrictA1);
        var propertyId = await MakePropertyAsync(listingOffice.Owner.Id, listingOffice.AgencyId, ListingType.ForSale, GovA, DistrictA1);

        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", null, null, propertyId));

        Assert.Equal([listingOffice.AgencyId], (await AssignedAgenciesAsync(reference)).ToArray());
        var lead = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PublicLeads.AsNoTracking().SingleAsync());
        Assert.Equal(propertyId, lead.PropertyId);
        Assert.Equal(GovA, lead.GovernorateId); // the place comes from the listing
        Assert.Equal(DistrictA1, lead.DistrictId);
    }

    [Fact]
    public async Task LeadFromAPrivateOwnersListing_GoesToTheOfficesAroundIt()
    {
        var owner = await Factory.SeedUserAsync("private-owner");
        var near = await MakeOfficeAsync("near", GovA, DistrictA1);
        var propertyId = await MakePropertyAsync(owner.Id, null, ListingType.ForRent, GovA, DistrictA1);

        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Rent", null, null, propertyId));

        Assert.Contains(near.AgencyId, await AssignedAgenciesAsync(reference));
    }

    [Fact]
    public async Task ListingThatCannotBeBoughtOrIsNotOnTheMarket_IsRefused()
    {
        await MakeOfficeAsync("a1", GovA);
        var owner = await Factory.SeedUserAsync("o");
        var rentOnly = await MakePropertyAsync(owner.Id, null, ListingType.ForRent, GovA);

        var mismatch = await Anonymous.PostAsJsonAsync("/api/public-leads", Lead(NewKey(), NewPhone(), "Buy", null, null, rentOnly));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, mismatch.StatusCode);

        var missing = await Anonymous.PostAsJsonAsync("/api/public-leads", Lead(NewKey(), NewPhone(), "Buy", null, null, Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.StatusCode);
        Assert.Equal(0, await LeadCountAsync());
    }

    [Fact]
    public async Task NoEligibleOffice_StillSavesTheLead_AndAnAdministratorCanRedistribute()
    {
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovB));
        var leadId = await LeadIdAsync(reference);

        var detail = await Json(await Admin.GetAsync($"/api/admin/leads/{leadId}"));
        Assert.Equal("NoEligibleOffice", detail.GetProperty("status").GetString());
        Assert.Empty(detail.GetProperty("offices").EnumerateArray());

        // A new office appears; the administrator sends the request to it explicitly.
        var late = await MakeOfficeAsync("late", GovB);
        var result = await Json(await Admin.PostAsJsonAsync($"/api/admin/leads/{leadId}/redistribute", new { agencyIds = new[] { late.AgencyId } }));
        Assert.Equal(1, result.GetProperty("added").GetInt32());
        Assert.Equal("Distributed", result.GetProperty("status").GetString());

        // Redistributing again by rule adds nobody new (the only office already has it) and never duplicates.
        var again = await Json(await Admin.PostAsJsonAsync($"/api/admin/leads/{leadId}/redistribute", new { extraCount = 3 }));
        Assert.Equal(0, again.GetProperty("added").GetInt32());
        Assert.Equal(1, await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments.CountAsync()));
        Assert.Equal(1, await LeadCountAsync());
    }

    [Fact]
    public async Task Redistribute_ByRule_AddsTheNextBestOffices_WithoutRepeating()
    {
        for (var i = 0; i < 7; i++) await MakeOfficeAsync($"o{i}", GovA);
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));
        var leadId = await LeadIdAsync(reference);
        Assert.Equal(5, (await AssignedAgenciesAsync(reference)).Count);

        var result = await Json(await Admin.PostAsJsonAsync($"/api/admin/leads/{leadId}/redistribute", new { extraCount = 5 }));

        Assert.Equal(2, result.GetProperty("added").GetInt32());
        Assert.Equal(7, (await AssignedAgenciesAsync(reference)).Count);
        Assert.Equal(1, await LeadCountAsync());
    }

    [Fact]
    public async Task EachOffice_GetsExactlyOneNotice_WithoutPersonalData_AndRetriesDoNotRepeat()
    {
        var a = await MakeOfficeAsync("a", GovA, DistrictA1);
        var b = await MakeOfficeAsync("b", GovA);
        var phone = NewPhone();

        var reference = await SubmitAsync(Lead(NewKey(), phone, "Buy", GovA, DistrictA1));
        var assignmentOfA = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments.AsNoTracking()
            .Where(x => x.AgencyId == a.AgencyId).Select(x => x.Id).SingleAsync());

        async Task<List<HudhudNestApi.Domain.Notifications.Entities.Notification>> Notices()
            => await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().Notifications.AsNoTracking()
                .Where(n => n.Type == NotificationType.LeadReceived).ToListAsync());

        var first = await Notices();
        Assert.Equal(2, first.Count);
        Assert.Equal(new[] { a.Owner.Id, b.Owner.Id }.Order(), first.Select(n => n.RecipientId).Order());
        var forA = first.Single(n => n.RecipientId == a.Owner.Id);
        Assert.Equal(assignmentOfA, forA.RelatedEntityId);
        Assert.Contains(reference, forA.Message);
        Assert.DoesNotContain("Test Visitor", forA.Message);
        Assert.DoesNotContain(phone, forA.Message);

        // Every assignment is marked as notified, and running the dispatcher and the sweep again changes nothing.
        await Factory.InScopeAsync(async s =>
        {
            var dispatcher = s.GetRequiredService<LeadNotificationDispatcher>();
            await dispatcher.DispatchForLeadAsync(await s.GetRequiredService<AppDbContext>().PublicLeads.Select(l => l.Id).SingleAsync(), CancellationToken.None);
            await dispatcher.SweepAsync(50, CancellationToken.None);
        });
        Assert.Equal(2, (await Notices()).Count);
        Assert.All(
            await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments.AsNoTracking().ToListAsync()),
            x => Assert.NotNull(x.NotifiedAt));
    }

    [Fact]
    public async Task FailedNotice_IsRecorded_AndSafelyRetriedByTheSweep()
    {
        var office = await MakeOfficeAsync("a", GovA);
        var reference = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));

        // Simulate "the first try never happened": clear the marker and the stored notice, then let the sweep run.
        await Factory.InScopeAsync(async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            await db.Notifications.Where(n => n.Type == NotificationType.LeadReceived).ExecuteDeleteAsync();
            await db.LeadAssignments.ExecuteUpdateAsync(u => u.SetProperty(a => a.NotifiedAt, (DateTime?)null)
                .SetProperty(a => a.CreatedAt, DateTime.UtcNow.AddMinutes(-10)));
        });

        var sent = await Factory.InScopeAsync(s => s.GetRequiredService<LeadNotificationDispatcher>().SweepAsync(50, CancellationToken.None));
        Assert.Equal(1, sent);
        Assert.Equal(1, await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().Notifications
            .CountAsync(n => n.Type == NotificationType.LeadReceived && n.RecipientId == office.Owner.Id)));
        Assert.Equal(0, await Factory.InScopeAsync(s => s.GetRequiredService<LeadNotificationDispatcher>().SweepAsync(50, CancellationToken.None)));
        Assert.NotNull(reference);
    }

    [Fact]
    public async Task SignedInVisitor_LeadIsLinkedToTheAccount()
    {
        await MakeOfficeAsync("a", GovA);
        var visitor = await Factory.SeedUserAsync("visitor");

        var response = await As(visitor).PostAsJsonAsync("/api/public-leads", Lead(NewKey(), NewPhone(), "Buy", GovA));
        await Json(response, HttpStatusCode.Created);

        var lead = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PublicLeads.AsNoTracking().SingleAsync());
        Assert.Equal(visitor.Id, lead.UserId);
        var list = await Json(await Admin.GetAsync("/api/admin/leads?accountOnly=true"));
        Assert.Equal(1, list.GetProperty("totalCount").GetInt32());
        var anon = await Json(await Admin.GetAsync("/api/admin/leads?accountOnly=false"));
        Assert.Equal(0, anon.GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task NeighbouringGovernorate_IsUsedOnlyWhenTheOwnGovernorateCannotSupplyTheMinimum()
    {
        using var strict = new Integration.Tests.Investments.InvestmentApiTestFactory(new Dictionary<string, string?>
        {
            ["Leads:MinimumCoverage"] = "3",
            ["Leads:MaxPerClientHour"] = "1000",
            ["Leads:ChallengeAfterPerClientHour"] = "1000",
            ["Leads:MaxPerPhoneDay"] = "50",
        });
        await strict.PrepareDatabaseAsync();
        await strict.InScopeAsync(s => HudhudNestApi.Infrastructure.Persistence.Seeds.DatabaseSeeder.SeedAsync(s));
        int neighbour = 0;
        await strict.InScopeAsync(async s =>
        {
            var provider = s.GetRequiredService<HudhudNestApi.Application.Valuation.Interfaces.IGovernorateNeighborProvider>();
            neighbour = (await provider.GetNeighborIdsAsync(GovA)).First();
        });

        var admin = await strict.SeedUserAsync("strict-admin", HudhudNestApi.Domain.Users.Constants.RoleNames.Admin);
        var owner = await strict.SeedUserAsync("strict-office");
        (await strict.AuthedClient(admin.AccessToken).PostAsJsonAsync($"/api/admin/users/{owner.Id}/subscription/activate", new { tier = "basic", durationDays = 30 })).EnsureSuccessStatusCode();
        Guid agencyId = default;
        await strict.InScopeAsync(async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            var agency = HudhudNestApi.Domain.Agencies.Entities.Agency.Create($"nb {Token}", $"nb-{Token}", owner.Id, "SY", DateTime.UtcNow);
            agency.GovernorateId = neighbour;
            db.Agencies.Add(agency);
            await db.SaveChangesAsync();
            agencyId = agency.Id;
        });

        var response = await strict.CreateClient().PostAsJsonAsync("/api/public-leads", Lead(NewKey(), NewPhone(), "Buy", GovA));
        await Json(response, HttpStatusCode.Created);

        var level = await strict.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments.AsNoTracking()
            .Where(a => a.AgencyId == agencyId).Select(a => a.MatchLevel).SingleAsync());
        Assert.Equal(LeadMatchLevel.NeighboringGovernorate, level);
    }
}
