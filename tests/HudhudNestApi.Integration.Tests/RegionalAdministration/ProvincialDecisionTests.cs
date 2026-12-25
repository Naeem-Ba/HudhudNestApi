using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Moderation.Entities;
using HudhudNestApi.Domain.Services.Entities;
using HudhudNestApi.Domain.Services.Enums;
using HudhudNestApi.Domain.ShortStay.Entities;
using ServiceProvider = HudhudNestApi.Domain.Services.Entities.ServiceProvider;

namespace HudhudNestApi.Integration.Tests.RegionalAdministration;

/// <summary>Section 20, Lifecycle and Audit, from the province administrator's side.</summary>
public sealed class ProvincialDecisionTests : RegionalTestBase
{
    [Fact(DisplayName = "Hide and restore: the listing, its restriction, the decision, the owner's notice and the older columns agree")]
    public async Task HideThenRestore()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var owner = await OwnerAsync();
        var id = await PropertyAsync(owner, Damascus);

        var hidden = await OkAsync(await HideAsync(id, admin.Token));
        Assert.Equal(await VersionOfAsync<Property>(id), hidden.GetProperty("newVersion").GetUInt32());
        var (property, restriction, decision) = await DbAsync(async db => (
            await db.Properties.AsNoTracking().SingleAsync(p => p.Id == id),
            await db.AdministrativeRestrictions.AsNoTracking().SingleAsync(r => r.PropertyId == id),
            await db.AdministrativeDecisions.AsNoTracking().SingleAsync(d => d.ResourceId == id)));
        Assert.False(property.IsPublished);
        Assert.Equal(Reason, property.TakenDownReason);
        Assert.Equal((RestrictionAuthority.Provincial, (bool?)true, decision.Id), (restriction.Authority, restriction.WasPublishedBefore, restriction.ImposedByDecisionId!.Value));
        Assert.Equal(("listings.hide", "ProvinceAdmin", admin.Id, admin.AssignmentId, Damascus, Damascus, "FAKE_LISTING"),
            (decision.Action, decision.ActorRole, decision.ActorUserId, decision.ActorAssignmentId!.Value, decision.ScopeGovernorateId!.Value, decision.ResourceGovernorateId!.Value, decision.ReasonCode));
        Assert.False(string.IsNullOrWhiteSpace(decision.CorrelationId));
        Assert.Equal(1, await DbAsync(db => db.Notifications.CountAsync(n => n.RecipientId == owner)));

        await FailsAsync(await HideAsync(id, admin.Token), HttpStatusCode.Conflict, "ALREADY_RESTRICTED");
        await OkAsync(await RestoreAsync(id, admin.Token));
        Assert.True(await IsPublishedAsync(id));
        await FailsAsync(await RestoreAsync(id, admin.Token), HttpStatusCode.Conflict, "NOT_RESTRICTED");

        var log = await OkAsync(await GetAsync("/api/provincial/decisions", admin.Token));
        Assert.Equal(["listings.restore", "listings.hide"], log.GetProperty("items").EnumerateArray().Select(d => d.GetProperty("action").GetString()));
    }

    [Fact(DisplayName = "Short stays follow the same rules")]
    public async Task ShortStay_HideAndRestore()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var id = await StayAsync(await OwnerAsync(), Damascus);
        await OkAsync(await PostAsync($"/api/provincial/listings/short-stay/{id}/hide", Command(await VersionOfAsync<ShortStayListing>(id)), admin.Token));
        Assert.False(await DbAsync(db => db.ShortStayListings.Where(l => l.Id == id).Select(l => l.IsPublished).SingleAsync()));
        await OkAsync(await PostAsync($"/api/provincial/listings/short-stay/{id}/restore", Command(await VersionOfAsync<ShortStayListing>(id), "ISSUE_RESOLVED"), admin.Token));
        Assert.True(await DbAsync(db => db.ShortStayListings.Where(l => l.Id == id).Select(l => l.IsPublished).SingleAsync()));
    }

    [Fact(DisplayName = "LC-07: restoring never publishes what was not public before")]
    public async Task Restore_DoesNotPublishADraft()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var owner = await Factory.SeedUserAsync("owner", "User");
        var draft = await PropertyAsync(owner.Id, Damascus, published: false);
        await OkAsync(await HideAsync(draft, admin.Token));
        await OkAsync(await RestoreAsync(draft, admin.Token));
        Assert.False(await IsPublishedAsync(draft));

        // Public when hidden, then withdrawn by its owner while hidden.
        var withdrawn = await PropertyAsync(owner.Id, Damascus);
        await OkAsync(await HideAsync(withdrawn, admin.Token));
        await PostAsync($"/api/properties/{withdrawn}/unpublish", new { }, owner.AccessToken);
        await OkAsync(await RestoreAsync(withdrawn, admin.Token));
        Assert.False(await IsPublishedAsync(withdrawn));
    }

    [Fact(DisplayName = "An owner cannot publish a listing an administrator hid")]
    public async Task Owner_CannotLiftARestriction()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var owner = await Factory.SeedUserAsync("owner", "User");
        var id = await PropertyAsync(owner.Id, Damascus);
        await OkAsync(await HideAsync(id, admin.Token));
        var answer = await PostAsync($"/api/properties/{id}/publish", new { }, owner.AccessToken);
        Assert.True((int)answer.StatusCode is >= 400 and < 500, answer.StatusCode.ToString());
        Assert.False(await IsPublishedAsync(id));
        Assert.True(await DbAsync(db => db.AdministrativeRestrictions.AnyAsync(r => r.PropertyId == id && r.LiftedAt == null)));
    }

    [Fact(DisplayName = "AU-06: a central restriction cannot be lifted locally, and both must be lifted before the listing returns")]
    public async Task CentralDecision_IsStronger()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var id = await PropertyAsync(await OwnerAsync(), Damascus);
        await OkAsync(await HideAsync(id, admin.Token));
        await OkAsync(await PostAsync($"/api/admin/properties/{id}/take-down", new { reason = "Central reason text" }));

        await FailsAsync(await RestoreAsync(id, admin.Token), HttpStatusCode.Conflict, "DECISION_BY_CENTRAL_ADMIN");
        Assert.False(await IsPublishedAsync(id));

        // The province sees that central decided and the code, not the words.
        var text = await (await GetAsync($"/api/provincial/listings/property/{id}", admin.Token)).Content.ReadAsStringAsync();
        Assert.Contains("Central", text);
        Assert.DoesNotContain("Central reason text", text);

        await OkAsync(await PostAsync($"/api/admin/properties/{id}/restore", new { reason = Reason }));
        Assert.True(await IsPublishedAsync(id)); // Central lifts every human restriction.
        Assert.Equal(0, await DbAsync(db => db.AdministrativeRestrictions.CountAsync(r => r.PropertyId == id && r.LiftedAt == null)));
    }

    [Fact(DisplayName = "AU-05: one key, five simultaneous requests, one decision; the same key for another request is refused")]
    public async Task Idempotency()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var owner = await OwnerAsync();
        var id = await PropertyAsync(owner, Damascus);
        var key = Guid.NewGuid();
        var body = Command(await VersionOfAsync<Property>(id));
        var url = $"/api/provincial/listings/property/{id}/hide";

        var answers = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => PostAsync(url, body, admin.Token, key)));
        var results = new List<JsonElement>();
        foreach (var answer in answers) results.Add(await OkAsync(answer));
        Assert.Single(results.Select(r => r.GetProperty("decisionId").GetGuid()).Distinct());
        Assert.Equal(4, results.Count(r => r.GetProperty("replayed").GetBoolean()));
        Assert.Equal(1, await DbAsync(db => db.AdministrativeDecisions.CountAsync(d => d.ResourceId == id)));
        Assert.Equal(1, await DbAsync(db => db.Notifications.CountAsync(n => n.RecipientId == owner)));

        await FailsAsync(await PostAsync(url, Command(1, "SAFETY"), admin.Token, key), HttpStatusCode.Conflict, "IDEMPOTENCY_KEY_REUSED");
        var other = await PropertyAsync(await OwnerAsync(), Damascus);
        await FailsAsync(await HideAsync(other, admin.Token, key), HttpStatusCode.Conflict, "IDEMPOTENCY_KEY_REUSED");
        Assert.True(await IsPublishedAsync(other));

        await FailsAsync(await SendAsync(HttpMethod.Post, url, body, admin.Token, withKey: false), HttpStatusCode.UnprocessableEntity, "IDEMPOTENCY_KEY_REQUIRED");
    }

    [Fact(DisplayName = "A decision on an outdated version is refused, and simultaneous decisions leave one")]
    public async Task Versions()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var id = await PropertyAsync(await OwnerAsync(), Damascus);
        var seen = await VersionOfAsync<Property>(id);
        await DbAsync(db => db.Properties.Where(p => p.Id == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.Title, "Changed meanwhile")));
        await FailsAsync(await PostAsync($"/api/provincial/listings/property/{id}/hide", Command(seen), admin.Token), HttpStatusCode.Conflict, "CONCURRENCY_CONFLICT");

        var version = await VersionOfAsync<Property>(id);
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => PostAsync($"/api/provincial/listings/property/{id}/hide", Command(version), admin.Token)));
        Assert.Equal(1, answers.Count(a => a.StatusCode == HttpStatusCode.OK));
        Assert.Equal(7, answers.Count(a => a.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1, await DbAsync(db => db.AdministrativeRestrictions.CountAsync(r => r.PropertyId == id)));
        Assert.Equal(1, await DbAsync(db => db.AdministrativeDecisions.CountAsync(d => d.ResourceId == id)));
    }

    [Theory(DisplayName = "Every command needs a version, a known reason code and a real reason")]
    [InlineData(null, "SAFETY", Reason, "VERSION_REQUIRED")]
    [InlineData(1u, "BECAUSE", Reason, "REASON_CODE_UNKNOWN")]
    [InlineData(1u, "SAFETY", "short", "REASON_LENGTH")]
    [InlineData(1u, "SAFETY", "           ", "REASON_LENGTH")]
    public async Task IncompleteCommands_AreRefused(uint? version, string code, string reason, string expected)
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var id = await PropertyAsync(await OwnerAsync(), Damascus);
        var answer = await PostAsync($"/api/provincial/listings/property/{id}/hide", new { expectedVersion = version, reasonCode = code, reason }, admin.Token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, answer.StatusCode);
        Assert.Contains(expected, await answer.Content.ReadAsStringAsync());
        Assert.True(await IsPublishedAsync(id));
    }

    [Fact(DisplayName = "AU-01: when the decision row cannot be stored, nothing else is either")]
    public async Task NoAudit_NoEffect()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var owner = await OwnerAsync();
        var (listing, draftOwner) = (await PropertyAsync(owner, Damascus), await OwnerAsync());
        var agency = await AgencyAsync(owner, Damascus, AgencyApprovalStatus.Pending);
        var provider = await ProviderAsync(await OwnerAsync(), Damascus, Damascus);
        var application = await ApplicationAsync(draftOwner, Damascus, Damascus);
        var report = await ReportAsync(await OwnerAsync(), listing);
        var state = () => DbAsync(async db => string.Join('|',
            await db.Properties.Where(p => p.Id == listing).Select(p => p.IsPublished + ":" + p.TakenDownAt).SingleAsync(),
            (await db.Agencies.SingleAsync(a => a.Id == agency)).ApprovalStatus, (await db.ServiceProviders.SingleAsync(p => p.Id == provider)).Status,
            (await db.ServiceProviderApplications.SingleAsync(a => a.Id == application)).Status, (await db.ListingReports.SingleAsync(r => r.Id == report)).Status,
            await db.ServiceProviders.CountAsync(), await db.AdministrativeRestrictions.CountAsync(), await db.ListingReportEvents.CountAsync(),
            await db.ServiceProviderEvents.CountAsync(), await db.Notifications.CountAsync(), await db.ModerationCases.CountAsync(), await db.ConflictOfInterestReferrals.CountAsync()));

        var commands = new (string Url, object Body)[]
        {
            ($"listings/property/{listing}/hide", Command(await VersionOfAsync<Property>(listing))),
            ($"agencies/{agency}/approve", new { expectedVersion = await VersionOfAsync<Agency>(agency) }),
            ($"agencies/{agency}/reject", Command(await VersionOfAsync<Agency>(agency), "INVALID_LICENSE")),
            ($"agencies/{agency}/suspend", Command(await VersionOfAsync<Agency>(agency))),
            ($"service-providers/{provider}/suspend", Command(await VersionOfAsync<ServiceProvider>(provider))),
            ($"provider-applications/{application}/approve", new { expectedVersion = await VersionOfAsync<ServiceProviderApplication>(application), categories = new[] { "Cleaning" }, serviceAreaGovernorateIds = new[] { Damascus } }),
            ($"provider-applications/{application}/reject", Command(await VersionOfAsync<ServiceProviderApplication>(application))),
            ($"listing-reports/{report}/actions", new { expectedVersion = await VersionOfAsync<ListingReport>(report), action = "StartReview" }),
            ("referrals", new { resourceType = "Property", resourceId = listing, reasonCode = "CONFLICT_DECLARED", reason = Reason }),
        };
        var before = await state();
        await DbAsync(db => db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE "AdministrativeDecisions" ADD CONSTRAINT "CK_Test_Fault" CHECK ("ActorRole" <> 'ProvinceAdmin') NOT VALID
            """));
        try
        {
            foreach (var (url, body) in commands)
            {
                Assert.Equal(HttpStatusCode.InternalServerError, (await PostAsync($"/api/provincial/{url}", body, admin.Token)).StatusCode);
                Assert.Equal(before, await state());
            }
            // The older central take-down goes through the same transaction.
            await DbAsync(db => db.Database.ExecuteSqlRawAsync("""
                ALTER TABLE "AdministrativeDecisions" DROP CONSTRAINT "CK_Test_Fault";
                ALTER TABLE "AdministrativeDecisions" ADD CONSTRAINT "CK_Test_Fault" CHECK ("Action" <> 'listings.hide') NOT VALID
                """));
            Assert.Equal(HttpStatusCode.InternalServerError, (await PostAsync($"/api/admin/properties/{listing}/take-down", new { reason = Reason })).StatusCode);
            Assert.Equal(before, await state());
        }
        finally
        {
            await DbAsync(db => db.Database.ExecuteSqlRawAsync("""ALTER TABLE "AdministrativeDecisions" DROP CONSTRAINT "CK_Test_Fault" """));
        }
        foreach (var (url, body) in commands.Take(2)) await OkAsync(await PostAsync($"/api/provincial/{url}", body, admin.Token));
    }

    [Fact(DisplayName = "LC-01/LC-02/LC-09: an office waits, is approved, suspended by its governorate, and its owner cannot undo that")]
    public async Task OfficeLifecycle()
    {
        var (damascus, homs) = (await ProvinceAdminAsync(Damascus), await ProvinceAdminAsync(Homs));
        var owner = await Factory.SeedUserAsync("office", "AgencyOwner");
        var agency = await AgencyAsync(owner.Id, Damascus, AgencyApprovalStatus.Pending);
        var slug = await DbAsync(db => db.Agencies.Where(a => a.Id == agency).Select(a => a.Slug).SingleAsync());
        await FailsPublicAsync(slug);

        var url = $"/api/provincial/agencies/{agency}";
        await OkAsync(await PostAsync($"{url}/approve", new { expectedVersion = await VersionOfAsync<Agency>(agency) }, damascus.Token));
        await OkAsync(await SendAsync(HttpMethod.Get, $"/api/agencies/{slug}", null, null));

        // A second answer to a settled question is refused; the office's seat is now fixed for its owner.
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync($"{url}/reject", Command(await VersionOfAsync<Agency>(agency)), damascus.Token)).StatusCode);

        var (inDamascus, inHoms, draft) = (await PropertyAsync(owner.Id, Damascus, agency), await PropertyAsync(owner.Id, Homs, agency),
            await PropertyAsync(owner.Id, Damascus, agency, published: false));
        await OkAsync(await PostAsync($"{url}/suspend", Command(await VersionOfAsync<Agency>(agency), "REPEATED_VIOLATIONS"), damascus.Token));
        await FailsPublicAsync(slug);

        // Policy 4: every linked listing leaves the site, in every governorate, and what it was is remembered.
        Assert.False(await IsPublishedAsync(inDamascus));
        Assert.False(await IsPublishedAsync(inHoms));
        var held = await DbAsync(db => db.AdministrativeRestrictions.AsNoTracking().Where(r => r.PropertyId != null && r.LiftedAt == null).ToListAsync());
        Assert.Equal(new[] { inDamascus, inHoms }.Order(), held.Select(r => r.PropertyId!.Value).Order());
        Assert.All(held, r => Assert.True(r is { ReasonCode: "AGENCY_SUSPENDED", WasPublishedBefore: true }));
        // Neither the other governorate nor central administration brings one back while the office is suspended.
        await FailsAsync(await RestoreAsync(inHoms, homs.Token), HttpStatusCode.Conflict, "NOT_RESTRICTED");
        await FailsAsync(await PostAsync($"/api/admin/properties/{inHoms}/restore", new { reason = Reason }), HttpStatusCode.Conflict, "AGENCY_ADMIN_SUSPENDED");

        await SendAsync(HttpMethod.Delete, $"/api/agencies/{agency}", null, owner.AccessToken);
        await FailsAsync(await PostAsync($"/api/agencies/{agency}/reactivate", new { }, owner.AccessToken), HttpStatusCode.Conflict, "AGENCY_ADMIN_SUSPENDED");
        var heir = await OwnerAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync($"/api/agencies/{agency}/transfer-ownership", new { newOwnerUserId = heir }, owner.AccessToken)).StatusCode);
        await FailsPublicAsync(slug);

        await OkAsync(await PostAsync($"{url}/reactivate", Command(await VersionOfAsync<Agency>(agency), "ISSUE_RESOLVED"), damascus.Token));
        // Policy 4: nothing is published by itself; the listings are free and the owner decides about each.
        foreach (var id in new[] { inDamascus, inHoms, draft })
        {
            Assert.False(await IsPublishedAsync(id));
            Assert.False(await DbAsync(db => db.Properties.Where(p => p.Id == id).Select(p => p.TakenDownAt != null).SingleAsync()));
        }
        Assert.True(await DbAsync(async db =>
        {
            var again = await db.Properties.SingleAsync(p => p.Id == inDamascus);
            again.Publish();
            await db.SaveChangesAsync();
            return again.IsPublished;
        }));
        // The owner's own switch was off, and lifting the suspension did not turn it on.
        Assert.False(await DbAsync(db => db.Agencies.Where(a => a.Id == agency).Select(a => a.IsActive).SingleAsync()));

        async Task FailsPublicAsync(string s) => Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, $"/api/agencies/{s}", null, null)).StatusCode);
    }

    [Fact(DisplayName = "Policy 4: an earlier restriction outlives the suspension, and lifting it later by an automatic rule publishes nothing")]
    public async Task EarlierRestrictions_OutliveTheSuspension()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var owner = await OwnerAsync();
        var agency = await AgencyAsync(owner, Damascus);
        var (hidden, expired) = (await PropertyAsync(owner, Damascus, agency), await PropertyAsync(owner, Damascus, agency));
        await OkAsync(await HideAsync(hidden, admin.Token));
        await Factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<Infrastructure.Persistence.AppDbContext>();
            var property = await db.Properties.SingleAsync(p => p.Id == expired);
            await services.GetRequiredService<Infrastructure.Administration.AdministrativeRestrictionService>()
                .ImposeSystemAsync(Infrastructure.Administration.ListingHandle.For(property), "AGENCY_PLAN_EXPIRED", default);
            return await db.SaveChangesAsync();
        });

        var url = $"/api/provincial/agencies/{agency}";
        await OkAsync(await PostAsync($"{url}/suspend", Command(await VersionOfAsync<Agency>(agency)), admin.Token));
        await OkAsync(await PostAsync($"{url}/reactivate", Command(await VersionOfAsync<Agency>(agency), "ISSUE_RESOLVED"), admin.Token));

        var left = await DbAsync(db => db.AdministrativeRestrictions.AsNoTracking().Where(r => r.PropertyId != null && r.LiftedAt == null).ToListAsync());
        Assert.Equal(["AGENCY_PLAN_EXPIRED", "FAKE_LISTING"], left.Select(r => r.ReasonCode).Order());
        await Factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<Infrastructure.Persistence.AppDbContext>();
            var property = await db.Properties.SingleAsync(p => p.Id == expired);
            await services.GetRequiredService<Infrastructure.Administration.AdministrativeRestrictionService>()
                .LiftSystemAsync(Infrastructure.Administration.ListingHandle.For(property), "AGENCY_PLAN_EXPIRED", default);
            return await db.SaveChangesAsync();
        });
        Assert.False(await IsPublishedAsync(expired)); // The plan was renewed, but the suspension came in between.
        await OkAsync(await RestoreAsync(hidden, admin.Token));
        Assert.False(await IsPublishedAsync(hidden));
    }

    [Fact(DisplayName = "Policy 4: publishing and suspending at the same moment never leaves a public listing of a suspended office")]
    public async Task PublishingDuringTheSuspension_IsRefusedOrHidden()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        for (var round = 0; round < 6; round++)
        {
            var owner = await OwnerAsync();
            var agency = await AgencyAsync(owner, Damascus);
            var drafts = new List<Guid>();
            for (var i = 0; i < 6; i++) drafts.Add(await PropertyAsync(owner, Damascus, agency, published: false));
            var version = await VersionOfAsync<Agency>(agency);
            var publishing = drafts.Select(id => DbAsync(async db =>
            {
                (await db.Properties.SingleAsync(p => p.Id == id)).Publish();
                try { return await db.SaveChangesAsync(); }
                catch (Exception e) when (e is DbUpdateException or Application.Common.Exceptions.ConflictException) { return 0; }
            }));
            var suspending = PostAsync($"/api/provincial/agencies/{agency}/suspend", Command(version), admin.Token);
            await Task.WhenAll([.. publishing, suspending]);
            await OkAsync(await suspending);
            Assert.Equal(0, await DbAsync(db => db.Properties.CountAsync(p => p.AgencyId == agency && p.IsPublished)));
        }
    }

    [Fact(DisplayName = "Policy 4: the database refuses a public listing of a suspended office even to a bulk update")]
    public async Task BulkPublish_IsRefusedByTheTrigger()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var owner = await OwnerAsync();
        var agency = await AgencyAsync(owner, Damascus);
        var draft = await PropertyAsync(owner, Damascus, agency, published: false);
        await OkAsync(await PostAsync($"/api/provincial/agencies/{agency}/suspend", Command(await VersionOfAsync<Agency>(agency)), admin.Token));
        var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            DbAsync(db => db.Properties.Where(p => p.Id == draft).ExecuteUpdateAsync(s => s.SetProperty(p => p.IsPublished, true))));
        Assert.Equal("CK_Listings_OfficeNotSuspended", error.ConstraintName);
    }

    [Fact(DisplayName = "Policy 3: a rejected office takes no new listing, not even a draft, and keeps the ones it has")]
    public async Task RejectedOffice_TakesNoNewListing()
    {
        var owner = await OwnerAsync();
        var agency = await AgencyAsync(owner, Damascus, AgencyApprovalStatus.Pending);
        var before = await PropertyAsync(owner, Damascus, agency);
        await DbAsync(async db => { (await db.Agencies.SingleAsync(a => a.Id == agency)).DecideApproval(false, DateTime.UtcNow); return await db.SaveChangesAsync(); });

        await Assert.ThrowsAsync<Application.Common.Exceptions.ConflictException>(() => PropertyAsync(owner, Damascus, agency, published: false));
        var free = await PropertyAsync(owner, Damascus);
        await Assert.ThrowsAsync<Application.Common.Exceptions.ConflictException>(() => DbAsync(async db =>
        {
            (await db.Properties.SingleAsync(p => p.Id == free)).SetAgency(agency);
            return await db.SaveChangesAsync();
        }));
        Assert.True(await IsPublishedAsync(before));
    }

    [Theory(DisplayName = "A rejected or suspended office cannot publish anything new; a waiting one can")]
    [InlineData(AgencyApprovalStatus.Pending, true)]
    [InlineData(AgencyApprovalStatus.Approved, true)]
    [InlineData(AgencyApprovalStatus.Rejected, false)]
    public async Task OfficeStanding_DecidesNewListings(AgencyApprovalStatus status, bool allowed)
    {
        var owner = await OwnerAsync();
        var agency = await AgencyAsync(owner, Damascus, status);
        if (allowed) Assert.True(await IsPublishedAsync(await PropertyAsync(owner, Damascus, agency)));
        else await Assert.ThrowsAsync<Application.Common.Exceptions.ConflictException>(() => PropertyAsync(owner, Damascus, agency));
    }

    [Fact(DisplayName = "Providers: suspend and reactivate locally, but never undo a central suspension")]
    public async Task ProviderLifecycle()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var id = await ProviderAsync(await OwnerAsync(), Damascus, Damascus);
        var url = $"/api/provincial/service-providers/{id}";
        await OkAsync(await PostAsync($"{url}/suspend", Command(await VersionOfAsync<ServiceProvider>(id)), admin.Token));
        await OkAsync(await PostAsync($"{url}/reactivate", Command(await VersionOfAsync<ServiceProvider>(id), "ISSUE_RESOLVED"), admin.Token));
        Assert.Equal(ServiceProviderStatus.Active, await StatusAsync(id));

        // Suspended before restriction rows existed: that was a central decision.
        await DbAsync(async db => { (await db.ServiceProviders.SingleAsync(p => p.Id == id)).Suspend("Old central decision", DateTime.UtcNow); return await db.SaveChangesAsync(); });
        await FailsAsync(await PostAsync($"{url}/reactivate", Command(await VersionOfAsync<ServiceProvider>(id), "ISSUE_RESOLVED"), admin.Token), HttpStatusCode.Conflict, "DECISION_BY_CENTRAL_ADMIN");
        Assert.Equal(ServiceProviderStatus.Suspended, await StatusAsync(id));

        // Nor through the side door of approving a new application of the same person.
        var user = await DbAsync(db => db.ServiceProviders.Where(p => p.Id == id).Select(p => p.UserId).SingleAsync());
        var application = await ApplicationAsync(user, Damascus, Damascus);
        await FailsAsync(await PostAsync($"/api/provincial/provider-applications/{application}/approve",
            new { expectedVersion = await VersionOfAsync<ServiceProviderApplication>(application), categories = new[] { "Cleaning" }, serviceAreaGovernorateIds = new[] { Damascus } }, admin.Token),
            HttpStatusCode.Conflict, "DECISION_BY_CENTRAL_ADMIN");
        Assert.Equal(ServiceProviderStatus.Suspended, await StatusAsync(id));
    }

    private Task<ServiceProviderStatus> StatusAsync(Guid id) => DbAsync(db => db.ServiceProviders.Where(p => p.Id == id).Select(p => p.Status).SingleAsync());

    [Fact(DisplayName = "Approving an application creates a provider seated in the governorate; more than was asked for is refused")]
    public async Task ApplicationApproval()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var applicant = await OwnerAsync();
        var id = await ApplicationAsync(applicant, Damascus, Damascus);
        var url = $"/api/provincial/provider-applications/{id}/approve";
        var tooMuch = new { expectedVersion = await VersionOfAsync<ServiceProviderApplication>(id), categories = new[] { "Cleaning" }, serviceAreaGovernorateIds = new[] { Damascus, Homs } };
        Assert.Equal(HttpStatusCode.Conflict, (await PostAsync(url, tooMuch, admin.Token)).StatusCode);
        await OkAsync(await PostAsync(url, new { expectedVersion = await VersionOfAsync<ServiceProviderApplication>(id), categories = new[] { "Cleaning" }, serviceAreaGovernorateIds = new[] { Damascus } }, admin.Token));
        var provider = await DbAsync(db => db.ServiceProviders.AsNoTracking().SingleAsync(p => p.UserId == applicant));
        Assert.Equal((Damascus, ServiceProviderStatus.Active), (provider.HeadquartersGovernorateId!.Value, provider.Status));
    }

    [Fact(DisplayName = "Reports: review, close, and only what was closed locally can be reopened locally")]
    public async Task Reports()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var listing = await PropertyAsync(await OwnerAsync(), Damascus);
        var id = await ReportAsync(await OwnerAsync(), listing);
        async Task<HttpResponseMessage> Act(object body) => await PostAsync($"/api/provincial/listing-reports/{id}/actions", body, admin.Token);

        await OkAsync(await Act(new { expectedVersion = await VersionOfAsync<ListingReport>(id), action = "StartReview" }));
        await OkAsync(await Act(new { expectedVersion = await VersionOfAsync<ListingReport>(id), action = "Close", outcome = "NoViolation", reasonCode = "NO_VIOLATION", reason = Reason }));
        await OkAsync(await Act(new { expectedVersion = await VersionOfAsync<ListingReport>(id), action = "Reopen", reasonCode = "OTHER", reason = Reason }));

        await OkAsync(await PostAsync($"/api/admin/listing-reports/{id}/close", new { outcome = "NoViolation", note = Reason, reason = Reason }));
        await FailsAsync(await Act(new { expectedVersion = await VersionOfAsync<ListingReport>(id), action = "Reopen", reasonCode = "OTHER", reason = Reason }), HttpStatusCode.Conflict, "DECISION_BY_CENTRAL_ADMIN");
    }

    [Fact(DisplayName = "A case that was referred can no longer be decided, nor its listing restored, by the governorate")]
    public async Task ReferredCase_BelongsToCentral()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var id = await PropertyAsync(await OwnerAsync(), Damascus);
        await OkAsync(await HideAsync(id, admin.Token));
        await OkAsync(await PostAsync("/api/provincial/referrals", new { resourceType = "Property", resourceId = id, reasonCode = "LEGAL", reason = Reason }, admin.Token));
        await FailsAsync(await RestoreAsync(id, admin.Token), HttpStatusCode.Conflict, "REFERRED_TO_CENTRAL");

        var queue = await OkAsync(await GetAsync("/api/admin/regional/queues/central"));
        var item = Assert.Single(queue.GetProperty("items").EnumerateArray());
        Assert.Equal("LEGAL", item.GetProperty("centralReason").GetString());
        await OkAsync(await PostAsync($"/api/admin/regional/moderation/cases/{Id(item)}/decision",
            new { expectedVersion = Version(item), outcome = "NoViolation", reasonCode = "NO_VIOLATION", reason = Reason }));
        await OkAsync(await RestoreAsync(id, admin.Token));
    }

    [Fact(DisplayName = "An office or a provider that was referred cannot be decided about by the governorate either")]
    public async Task ReferredOfficeAndProvider_BelongToCentral()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var agency = await AgencyAsync(await OwnerAsync(), Damascus);
        var provider = await ProviderAsync(await OwnerAsync(), Damascus, Damascus);
        foreach (var (type, id) in new[] { ("Agency", agency), ("ServiceProvider", provider) })
            await OkAsync(await PostAsync("/api/provincial/referrals", new { resourceType = type, resourceId = id, reasonCode = "LEGAL", reason = Reason }, admin.Token));

        await FailsAsync(await PostAsync($"/api/provincial/agencies/{agency}/suspend", Command(await VersionOfAsync<Agency>(agency)), admin.Token), HttpStatusCode.Conflict, "REFERRED_TO_CENTRAL");
        await FailsAsync(await PostAsync($"/api/provincial/service-providers/{provider}/suspend", Command(await VersionOfAsync<ServiceProvider>(provider)), admin.Token), HttpStatusCode.Conflict, "REFERRED_TO_CENTRAL");
        foreach (var url in new[] { $"agencies/{agency}", $"service-providers/{provider}" })
        {
            var detail = await OkAsync(await GetAsync($"/api/provincial/{url}", admin.Token));
            Assert.Equal(["refer"], detail.GetProperty("allowedActions").EnumerateArray().Select(a => a.GetString()));
        }
    }

    [Fact(DisplayName = "A listing that is already public cannot join an office that may not publish")]
    public async Task PublicListing_CannotJoinRejectedOffice()
    {
        var owner = await Factory.SeedUserAsync("joins", "AgencyOwner");
        var agency = await AgencyAsync(owner.Id, Damascus, AgencyApprovalStatus.Rejected);
        await Factory.JoinAgencyAsync(owner.Id, agency);
        var listing = await PropertyAsync(owner.Id, Damascus);
        var answer = await PostAsync($"/api/properties/{listing}/office", new { }, owner.AccessToken);
        Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode);
        Assert.Null(await DbAsync(db => db.Properties.Where(p => p.Id == listing).Select(p => p.AgencyId).SingleAsync()));
    }

    [Fact(DisplayName = "Two reviewers' race for a case has one winner, and a decision needs a started review")]
    public async Task CaseReview()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var id = await PropertyAsync(await OwnerAsync(), Damascus);
        var caseId = await DbAsync(async db =>
        {
            var item = ModerationCase.Open(new(AdministrativeResourceType.Property, id), "REPORTED", ModerationRiskTier.High, 60, "[]", "test", DateTime.UtcNow.AddDays(1), DateTime.UtcNow);
            db.ModerationCases.Add(item);
            await db.SaveChangesAsync();
            return item.Id;
        });
        var url = $"/api/provincial/moderation/cases/{caseId}";
        var decision = new { expectedVersion = await VersionOfAsync<Property>(id), outcome = "NoViolation", reasonCode = "NO_VIOLATION", reason = Reason };
        await FailsAsync(await PostAsync($"{url}/decision", decision, admin.Token), HttpStatusCode.Conflict, "CASE_STATE");
        var start = new { expectedVersion = await VersionOfAsync<Property>(id) };
        var answers = await Task.WhenAll(PostAsync($"{url}/start", start, admin.Token), PostAsync($"{url}/start", start, admin.Token));
        Assert.Single(answers, a => a.StatusCode == HttpStatusCode.OK);
        await OkAsync(await PostAsync($"{url}/decision", decision with { expectedVersion = await VersionOfAsync<Property>(id) }, admin.Token));
        Assert.True(await IsPublishedAsync(id));
    }
}
