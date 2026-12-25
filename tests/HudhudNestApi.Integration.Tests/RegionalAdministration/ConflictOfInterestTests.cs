using System.Net;
using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Moderation.Entities;
using HudhudNestApi.Domain.Services.Entities;
using HudhudNestApi.Domain.ShortStay.Entities;

namespace HudhudNestApi.Integration.Tests.RegionalAdministration;

/// <summary>Section 20, CI-01..CI-05: every relation section 17 can detect, on every kind of command.</summary>
public sealed class ConflictOfInterestTests : RegionalTestBase
{
    private sealed record Setup(ProvinceAdmin Admin, string Url, object Body, AdministrativeResourceType Type, Guid Id);

    private async Task<Setup> ArrangeAsync(string relation)
    {
        // The interest exists first and is acknowledged, exactly the appointment the design allows.
        var person = await OwnerAsync();
        var stranger = await OwnerAsync();
        Guid id;
        switch (relation)
        {
            case "LISTING_OWNER": id = await PropertyAsync(person, Damascus); break;
            case "LISTING_AGENT": id = await PropertyAsync(stranger, Damascus, agentId: person); break;
            case "LISTING_OWNER:stay":
                id = await StayAsync(person, Damascus);
                return new(await AppointAsync(person, Damascus), $"listings/short-stay/{id}/hide", Command(await VersionOfAsync<ShortStayListing>(id)), AdministrativeResourceType.ShortStay, id);
            case "AGENCY_MEMBER:office":
                id = await AgencyAsync(stranger, Damascus);
                await Factory.JoinAgencyAsync(person, id);
                return new(await AppointAsync(person, Damascus), $"agencies/{id}/suspend", Command(await VersionOfAsync<Agency>(id)), AdministrativeResourceType.Agency, id);
            case "AGENCY_OWNER:listing": id = await PropertyAsync(stranger, Damascus, await AgencyAsync(person, Homs)); break;
            case "AGENCY_MEMBER":
                var office = await AgencyAsync(stranger, Damascus);
                await Factory.JoinAgencyAsync(person, office);
                id = await PropertyAsync(await OwnerAsync(), Damascus, office);
                break;
            case "SAME_AGENCY_OWNER":
                var shared = await AgencyAsync(await OwnerAsync(), Homs);
                await Factory.JoinAgencyAsync(person, shared);
                await Factory.JoinAgencyAsync(stranger, shared);
                id = await PropertyAsync(stranger, Damascus);
                break;
            case "PROVIDER_OWNER":
                id = await ProviderAsync(person, Damascus, Damascus);
                return new(await AppointAsync(person, Damascus), $"service-providers/{id}/suspend", Command(await VersionOfAsync<ServiceProvider>(id)), AdministrativeResourceType.ServiceProvider, id);
            case "PROVIDER_OWNER:application":
                id = await ApplicationAsync(person, Damascus, Damascus);
                return new(await AppointAsync(person, Damascus), $"provider-applications/{id}/reject", Command(await VersionOfAsync<ServiceProviderApplication>(id)), AdministrativeResourceType.ProviderApplication, id);
            case "PROVIDER_AGENCY":
                var firm = await AgencyAsync(person, Homs);
                id = await ProviderAsync(stranger, Damascus, Damascus);
                await DbAsync(db => db.ServiceProviders.Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.AgencyId, firm)));
                return new(await AppointAsync(person, Damascus), $"service-providers/{id}/suspend", Command(await VersionOfAsync<ServiceProvider>(id)), AdministrativeResourceType.ServiceProvider, id);
            case "SERVICE_PARTY":
                var provider = await ProviderAsync(stranger, Damascus, Damascus);
                id = await DbAsync(db => ProvincialScopeTests.SeedReviewAsync(db, provider, person));
                return new(await AppointAsync(person, Damascus), $"service-reviews/{id}/visibility",
                    new { hidden = true, reasonCode = "SAFETY", reason = Reason }, AdministrativeResourceType.ServiceReview, id);
            case "REPORT_PARTY":
                id = await ReportAsync(person, await PropertyAsync(stranger, Damascus));
                return new(await AppointAsync(person, Damascus), $"listing-reports/{id}/actions",
                    new { expectedVersion = await VersionOfAsync<ListingReport>(id), action = "StartReview" }, AdministrativeResourceType.Property, id);
            case "REPORT_PARTY:listing": // Reported it earlier, and now decides about the listing without naming the report.
                id = await PropertyAsync(stranger, Damascus);
                await ReportAsync(person, id);
                break;
            case "REFERRAL_PAIR":
                id = await PropertyAsync(stranger, Damascus);
                await DbAsync(db =>
                {
                    db.Add(Domain.Referrals.Entities.Referral.Create(person, stranger, "ABCDEFGH"[..Domain.Referrals.Entities.ReferralCode.CodeLength], DateTime.UtcNow));
                    return db.SaveChangesAsync();
                });
                break;
            case "INVESTMENT_PARTY":
                id = await PropertyAsync(stranger, Damascus);
                await Factory.SeedInvestmentProjectAsync(id, person);
                break;
            case "PAST_INVITATION":
            case "PAST_INVITATION:inviter":
                var former = await AgencyAsync(stranger, Damascus);
                await DbAsync(db =>
                {
                    var invitation = relation == "PAST_INVITATION"
                        ? AgencyInvitation.Create(former, stranger, person, DateTime.UtcNow) : AgencyInvitation.Create(former, person, stranger, DateTime.UtcNow);
                    invitation.Accept(DateTime.UtcNow); // Joined, and has left again: no membership row says so.
                    db.AgencyInvitations.Add(invitation);
                    return db.SaveChangesAsync();
                });
                id = await PropertyAsync(await OwnerAsync(), Damascus, former);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(relation), relation, null);
        }
        return new(await AppointAsync(person, Damascus), $"listings/property/{id}/hide", Command(await VersionOfAsync<Property>(id)), AdministrativeResourceType.Property, id);
    }

    [Theory(DisplayName = "CI-01: each detectable relation refuses the decision, changes nothing, and leaves one referral")]
    [InlineData("LISTING_OWNER")]
    [InlineData("LISTING_OWNER:stay")]
    [InlineData("LISTING_AGENT")]
    [InlineData("AGENCY_MEMBER:office")]
    [InlineData("AGENCY_OWNER:listing")]
    [InlineData("AGENCY_MEMBER")]
    [InlineData("SAME_AGENCY_OWNER")]
    [InlineData("PROVIDER_OWNER")]
    [InlineData("PROVIDER_OWNER:application")]
    [InlineData("PROVIDER_AGENCY")]
    [InlineData("SERVICE_PARTY")]
    [InlineData("REPORT_PARTY")]
    [InlineData("REPORT_PARTY:listing")]
    [InlineData("REFERRAL_PAIR")]
    [InlineData("INVESTMENT_PARTY")]
    [InlineData("PAST_INVITATION")]
    [InlineData("PAST_INVITATION:inviter")]
    public async Task EachRelation_RefusesAndRefers(string relation)
    {
        var setup = await ArrangeAsync(relation);
        var url = $"/api/provincial/{setup.Url}";

        await FailsAsync(await PostAsync(url, setup.Body, setup.Admin.Token), HttpStatusCode.Forbidden, "CONFLICT_OF_INTEREST");
        await FailsAsync(await PostAsync(url, setup.Body, setup.Admin.Token), HttpStatusCode.Forbidden, "CONFLICT_OF_INTEREST");

        var referral = Assert.Single(await DbAsync(db => db.ConflictOfInterestReferrals.AsNoTracking().ToListAsync()));
        Assert.Contains(relation.Split(':')[0], referral.RelationCodes);
        Assert.Equal((setup.Admin.Id, setup.Admin.AssignmentId, ConflictReferralOrigin.Detected), (referral.UserId, referral.AssignmentId, referral.Origin));
        Assert.Equal(0, await DbAsync(db => db.AdministrativeDecisions.CountAsync(d => d.ActorRole == "ProvinceAdmin")));
        Assert.Equal(0, await DbAsync(db => db.AdministrativeRestrictions.CountAsync()));
    }

    [Fact(DisplayName = "CI-01: many simultaneous attempts leave one open referral, and every answer is a refusal")]
    public async Task SimultaneousAttempts_LeaveOneReferral()
    {
        var setup = await ArrangeAsync("LISTING_OWNER");
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => PostAsync($"/api/provincial/{setup.Url}", setup.Body, setup.Admin.Token)));
        Assert.All(answers, a => Assert.Equal(HttpStatusCode.Forbidden, a.StatusCode));
        Assert.Equal(1, await DbAsync(db => db.ConflictOfInterestReferrals.CountAsync()));
        Assert.True(await IsPublishedAsync(setup.Id));
    }

    [Fact(DisplayName = "A referral that cannot be stored never turns into a permission")]
    public async Task LostReferral_StillRefuses()
    {
        var setup = await ArrangeAsync("LISTING_OWNER");
        await DbAsync(db => db.Database.ExecuteSqlRawAsync("""ALTER TABLE "ConflictOfInterestReferrals" ADD CONSTRAINT "CK_Test_Fault" CHECK (false) NOT VALID"""));
        try
        {
            await FailsAsync(await PostAsync($"/api/provincial/{setup.Url}", setup.Body, setup.Admin.Token), HttpStatusCode.Forbidden, "CONFLICT_OF_INTEREST");
        }
        finally
        {
            await DbAsync(db => db.Database.ExecuteSqlRawAsync("""ALTER TABLE "ConflictOfInterestReferrals" DROP CONSTRAINT "CK_Test_Fault" """));
        }
        Assert.True(await IsPublishedAsync(setup.Id));
    }

    [Fact(DisplayName = "CI-02: the person reported does not learn about the report, on any page")]
    public async Task ReportedAdministrator_LearnsNothing()
    {
        var person = await OwnerAsync();
        var own = await PropertyAsync(person, Damascus, title: "My own flat");
        var office = await AgencyAsync(person, Homs);
        var ofOffice = await PropertyAsync(await OwnerAsync(), Damascus, office);
        var predecessor = await ProvinceAdminAsync(Damascus);
        var reports = new[] { await ReportAsync(await OwnerAsync(), own), await ReportAsync(await OwnerAsync(), ofOffice) };
        foreach (var report in reports) // The predecessor already worked on both.
            await OkAsync(await PostAsync($"/api/provincial/listing-reports/{report}/actions", new { expectedVersion = await VersionOfAsync<ListingReport>(report), action = "StartReview" }, predecessor.Token));
        await OkAsync(await HideAsync(own, predecessor.Token));

        var next = await AssignAsync(person, Damascus);
        await ActivateAsync(next, replaces: predecessor.AssignmentId);
        var token = await TokenAsync(person);

        foreach (var report in reports)
            await FailsAsync(await GetAsync($"/api/provincial/listing-reports/{report}", token), HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
        Assert.Equal(0, Total(await OkAsync(await GetAsync("/api/provincial/listing-reports", token))));
        Assert.Equal(0, (await OkAsync(await GetAsync("/api/provincial/dashboard", token))).GetProperty("openReports").GetInt32());

        var log = await (await GetAsync("/api/provincial/decisions?pageSize=50", token)).Content.ReadAsStringAsync();
        Assert.DoesNotContain(own.ToString(), log);
        Assert.DoesNotContain(reports[0].ToString(), log);
        Assert.DoesNotContain(reports[1].ToString(), log);

        var detail = await OkAsync(await GetAsync($"/api/provincial/listings/property/{own}", token));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, detail.GetProperty("openReports").ValueKind);
        Assert.Equal(0, detail.GetProperty("decisions").GetArrayLength());
        Assert.Equal(["refer"], detail.GetProperty("allowedActions").EnumerateArray().Select(a => a.GetString()));
    }

    [Fact(DisplayName = "CI-03: a declared interest blocks its author for good, also after central administration settled it")]
    public async Task DeclaredInterest_IsFinal()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var id = await PropertyAsync(await OwnerAsync(), Damascus);
        await OkAsync(await PostAsync("/api/provincial/referrals", new { resourceType = "Property", resourceId = id, reasonCode = "CONFLICT_DECLARED", reason = Reason }, admin.Token));
        await FailsAsync(await HideAsync(id, admin.Token), HttpStatusCode.Forbidden, "CONFLICT_OF_INTEREST");

        var referral = Assert.Single((await OkAsync(await GetAsync("/api/admin/regional/referrals?status=Open"))).GetProperty("items").EnumerateArray());
        Assert.Equal("Declared", referral.GetProperty("origin").GetString());
        await OkAsync(await PostAsync($"/api/admin/properties/{id}/take-down", new { reason = Reason })); // Central decides.
        await OkAsync(await PostAsync($"/api/admin/regional/referrals/{Id(referral)}/resolve", Command(Version(referral), "OTHER")));

        await FailsAsync(await RestoreAsync(id, admin.Token), HttpStatusCode.Forbidden, "CONFLICT_OF_INTEREST");
        Assert.False(await IsPublishedAsync(id));
    }

    [Fact(DisplayName = "CI-03: the block on an office covers its listings and survives a new assignment")]
    public async Task DeclaredInterest_FollowsTheOfficeAndThePerson()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var agency = await AgencyAsync(await OwnerAsync(), Damascus);
        var listing = await PropertyAsync(await OwnerAsync(), Damascus, agency);
        await OkAsync(await PostAsync("/api/provincial/referrals", new { resourceType = "Agency", resourceId = agency, reasonCode = "CONFLICT_DECLARED", reason = Reason }, admin.Token));
        await FailsAsync(await HideAsync(listing, admin.Token), HttpStatusCode.Forbidden, "CONFLICT_OF_INTEREST");

        await OkAsync(await PostAsync($"/api/admin/regional/assignments/{admin.AssignmentId}/revoke", Command(await VersionOfAsync<AdministrativeAssignment>(admin.AssignmentId), "OTHER")));
        var again = await AppointAsync(admin.Id, Damascus);
        await FailsAsync(await PostAsync($"/api/provincial/agencies/{agency}/suspend", Command(await VersionOfAsync<Agency>(agency)), again.Token), HttpStatusCode.Forbidden, "CONFLICT_OF_INTEREST");
    }

    [Fact(DisplayName = "CI-05: KNOWN GAP. An office sold before the decision leaves no trace the check could find")]
    public async Task FormerOwnership_IsNotDetected()
    {
        // The day this fails, ownership history exists: move it to CI-01 and remove the gap from the risk register.
        var person = await OwnerAsync();
        var agency = await AgencyAsync(person, Damascus);
        var heir = await OwnerAsync();
        await DbAsync(async db => { (await db.Agencies.SingleAsync(a => a.Id == agency)).TransferOwnership(heir, DateTime.UtcNow); return await db.SaveChangesAsync(); });
        var admin = await AppointAsync(person, Damascus);
        await OkAsync(await PostAsync($"/api/provincial/agencies/{agency}/suspend", Command(await VersionOfAsync<Agency>(agency)), admin.Token));
    }

    [Fact(DisplayName = "Policy 7: a central administrator with an interest is refused, another one decides and settles the referral")]
    public async Task CentralRelation_Blocks()
    {
        var id = await PropertyAsync(Central.Id, Damascus);
        var url = $"/api/admin/properties/{id}/take-down";
        await FailsAsync(await PostAsync(url, new { reason = Reason }), HttpStatusCode.Forbidden, "CONFLICT_OF_INTEREST");
        Assert.True(await IsPublishedAsync(id));
        Assert.Equal(0, await DbAsync(db => db.AdministrativeDecisions.CountAsync(d => d.ResourceId == id)));

        var referral = Assert.Single((await OkAsync(await GetAsync("/api/admin/regional/referrals?status=Open"))).GetProperty("items").EnumerateArray());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, referral.GetProperty("governorateId").ValueKind);
        var resolve = $"/api/admin/regional/referrals/{Id(referral)}/resolve";
        await FailsAsync(await PostAsync(resolve, Command(Version(referral), "OTHER")), HttpStatusCode.Forbidden, "CONFLICT_OF_INTEREST");

        await OkAsync(await PostAsync(url, new { reason = Reason }, SecondCentral.AccessToken));
        await OkAsync(await PostAsync(resolve, Command(Version(referral), "OTHER"), SecondCentral.AccessToken));
        await FailsAsync(await PostAsync($"/api/admin/properties/{id}/restore", new { reason = Reason }), HttpStatusCode.Forbidden, "CONFLICT_OF_INTEREST");
        Assert.False(await IsPublishedAsync(id));
    }

    [Fact(DisplayName = "Policy 7: a second central administrator with an interest of their own cannot settle the first one's referral")]
    public async Task CentralReferral_IsNotSettledByAnotherInterestedPerson()
    {
        var id = await PropertyAsync(Central.Id, Damascus, agentId: SecondCentral.Id);
        await FailsAsync(await PostAsync($"/api/admin/properties/{id}/take-down", new { reason = Reason }), HttpStatusCode.Forbidden, "CONFLICT_OF_INTEREST");
        var referral = Assert.Single((await OkAsync(await GetAsync("/api/admin/regional/referrals?status=Open"))).GetProperty("items").EnumerateArray());
        await FailsAsync(await PostAsync($"/api/admin/regional/referrals/{Id(referral)}/resolve", Command(Version(referral), "OTHER"), SecondCentral.AccessToken),
            HttpStatusCode.Forbidden, "CONFLICT_OF_INTEREST");
    }

    [Theory(DisplayName = "Policy 7: the older central screens that bypass the engine refuse as well")]
    [InlineData("report")]
    [InlineData("application:request-info")]
    [InlineData("application:approve")]
    [InlineData("application:reject")]
    [InlineData("review")]
    [InlineData("provider:verification")]
    [InlineData("agency:verification")]
    public async Task CentralRelation_BlocksTheOlderCommands(string path)
    {
        HttpResponseMessage answer;
        Guid id;
        switch (path)
        {
            case "report":
                id = await ReportAsync(await OwnerAsync(), await PropertyAsync(Central.Id, Damascus));
                answer = await PostAsync($"/api/admin/listing-reports/{id}/close", new { outcome = "NoViolation", note = Reason });
                break;
            case "review":
                id = await DbAsync(async db => await ProvincialScopeTests.SeedReviewAsync(db, await ProviderAsync(Central.Id, Damascus, Damascus), await OwnerAsync()));
                answer = await SendAsync(HttpMethod.Put, $"/api/admin/service-requests/reviews/{id}/visibility", new { hidden = true, reason = Reason }, Central.AccessToken);
                break;
            case "provider:verification":
                id = await ProviderAsync(Central.Id, Damascus, Damascus);
                answer = await SendAsync(HttpMethod.Put, $"/api/admin/service-providers/{id}/verification", new { level = 2 }, Central.AccessToken);
                break;
            case "agency:verification":
                id = await AgencyAsync(Central.Id, Damascus);
                answer = await SendAsync(HttpMethod.Put, $"/api/admin/agencies/{id}/verification", new { status = "Verified", reason = Reason }, Central.AccessToken);
                break;
            default:
                id = await ApplicationAsync(Central.Id, Damascus, Damascus);
                answer = await PostAsync($"/api/admin/service-providers/applications/{id}/{path.Split(':')[1]}",
                    new { reason = Reason, message = Reason, note = Reason, approvedCategories = new[] { "Cleaning" }, approvedGovernorateIds = new[] { Damascus } });
                break;
        }
        await FailsAsync(answer, HttpStatusCode.Forbidden, "CONFLICT_OF_INTEREST");
        Assert.Equal(1, await DbAsync(db => db.ConflictOfInterestReferrals.CountAsync(r => r.ResourceId == id && r.AssignmentId == null)));
        Assert.Equal(0, await DbAsync(db => db.AdministrativeDecisions.CountAsync()));
    }
}
