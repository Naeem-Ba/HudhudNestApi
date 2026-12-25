using System.Net;
using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Investments.Enums;
using HudhudNestApi.Domain.Leads;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Payments.Entities;
using HudhudNestApi.Domain.Plans.Entities;
using HudhudNestApi.Domain.Reviews.Entities;
using HudhudNestApi.Domain.Services.Entities;
using HudhudNestApi.Domain.Transactions.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.RegionalAdministration;

/// <summary>
/// The findings of the independent review of 2026-12-24: the conflict rule on the administration endpoints that existed
/// before, a second approver made for the occasion, and what a suspended office still showed.
/// </summary>
public sealed class CentralConflictTests : RegionalTestBase
{
    /// <summary>One endpoint of every kind of subject. <paramref name="party"/> is the person with the interest.</summary>
    private async Task<(HttpMethod Method, string Url, object Body)> SubjectAsync(string subject, Guid party)
    {
        var body = new { reason = Reason, note = Reason, durationDays = 30, days = 30, plan = "Premium" };
        var stranger = await OwnerAsync();
        switch (subject)
        {
            case "feature": return (HttpMethod.Post, $"/api/admin/properties/{await PropertyAsync(party, Damascus)}/feature", body);
            case "extend": return (HttpMethod.Post, $"/api/admin/properties/{await PropertyAsync(party, Damascus)}/extend", body);
            case "extend:office":
                return (HttpMethod.Post, $"/api/admin/properties/{await PropertyAsync(stranger, Damascus, await AgencyAsync(party, Homs))}/extend", body);
            case "valuation": return (HttpMethod.Post, $"/api/admin/valuation-offices/{await AgencyAsync(party, Damascus)}/flag", body);
            case "founding": return (HttpMethod.Post, $"/api/admin/founding-offices/agencies/{await AgencyAsync(party, Damascus)}/grant", body);
            case "leads:block": return (HttpMethod.Post, $"/api/admin/leads/offices/{await AgencyAsync(party, Damascus)}/unblock", body);
            case "subscription": return (HttpMethod.Post, $"/api/admin/users/{party}/subscription/cancel", body);
            case "fee":
                var listing = await PropertyAsync(party, Damascus);
                return (HttpMethod.Post, $"/api/admin/payment-requests/extensions/{await RowAsync<Transaction>(("PropertyId", listing), ("PayerId", party))}/approve", body);
            case "fee:confirm":
                var featured = await PropertyAsync(party, Damascus);
                return (HttpMethod.Post, $"/api/properties/featured/{await RowAsync<Transaction>(("PropertyId", featured), ("PayerId", party))}/confirm", body);
            case "plan": return (HttpMethod.Post, $"/api/admin/payment-requests/plans/{await RowAsync<PlanRequest>(("UserId", party))}/approve", body);
            case "extra": return (HttpMethod.Post, $"/api/admin/payment-requests/extra-listings/{await RowAsync<ExtraListingRequest>(("UserId", party), ("AmountUsd", 1m))}/approve", body);
            case "refund":
                return (HttpMethod.Post, $"/api/admin/payments/orders/{await OrderAsync(party)}/refunds", new { amount = 1m, reason = Reason });
            case "refund:approve":
                var refund = await RowAsync<PaymentRefund>(("OrderId", await OrderAsync(party)), ("Amount", 1m), ("CurrencyCode", "USD"), ("Reason", Reason), ("IdempotencyKey", $"{Guid.NewGuid():N}"));
                return (HttpMethod.Post, $"/api/admin/payments/refunds/{refund}/approve", new { note = Reason });
            case "investment":
                var project = await Factory.SeedInvestmentProjectAsync(await PropertyAsync(party, Damascus), stranger, InvestmentProjectStatus.UnderReview);
                return (HttpMethod.Post, $"/api/admin/investments/projects/{project}/approve", body);
            case "investment:office":
                var offered = await Factory.SeedInvestmentProjectAsync(await PropertyAsync(stranger, Damascus), stranger, InvestmentProjectStatus.UnderReview,
                    offeringAgencyId: await AgencyAsync(party, Damascus));
                return (HttpMethod.Post, $"/api/admin/investments/projects/{offered}/reject", body);
            case "service":
                var request = await RowAsync<ServiceRequest>(("RequesterId", party), ("PropertyId", await PropertyAsync(stranger, Damascus)),
                    ("ServiceProviderId", await ProviderAsync(await OwnerAsync(), Damascus, Damascus)), ("RequestNumber", "SR-TEST-1"));
                return (HttpMethod.Put, $"/api/admin/service-requests/{request}/outcome", new { completed = true, adminNote = Reason });
            case "lead": return (HttpMethod.Post, $"/api/admin/leads/{await RowAsync<PublicLead>(("UserId", party), ("ReferenceCode", "RQ-TEST01"), ("GovernorateId", Damascus))}/close", body);
            case "referral":
                var referral = Domain.Referrals.Entities.Referral.Create(party, stranger, "ABCDEFGH"[..Domain.Referrals.Entities.ReferralCode.CodeLength], DateTime.UtcNow);
                await DbAsync(db => { db.Add(referral); return db.SaveChangesAsync(); });
                return (HttpMethod.Post, $"/api/admin/referrals/{referral.Id}/rewarded", body);
            case "report": return (HttpMethod.Post, $"/api/admin/listing-reports/{await ReportAsync(party, await PropertyAsync(stranger, Damascus))}/start-review", body);
            case "note": return (HttpMethod.Post, $"/api/admin/service-providers/applications/{await ApplicationAsync(party, Damascus, Damascus)}/notes", new { note = Reason });
            default: throw new ArgumentOutOfRangeException(nameof(subject), subject, null);
        }
    }

    private Task<Guid> OrderAsync(Guid userId) => RowAsync<PaymentOrder>(("UserId", userId), ("OrderNumber", $"{Guid.NewGuid():N}"[..12]),
        ("CurrencyCode", "USD"), ("UnitAmount", 1m), ("TotalAmount", 1m), ("PeriodDays", 30), ("Description", "Test"), ("IdempotencyKey", $"{Guid.NewGuid():N}"));

    /// <summary>Only who stands behind the row matters here; how it came to be is tested elsewhere.</summary>
    private Task<Guid> RowAsync<T>(params (string Column, object Value)[] values) where T : class =>
        DbAsync(db => ProvincialScopeTests.SeedRowAsync<T>(db, values.ToDictionary(v => v.Column, v => v.Value)));

    [Theory(DisplayName = "Policy 7: an interested central administrator is refused on the older endpoints, another one is not")]
    [InlineData("feature")]
    [InlineData("extend")]
    [InlineData("extend:office")]
    [InlineData("valuation")]
    [InlineData("founding")]
    [InlineData("leads:block")]
    [InlineData("subscription")]
    [InlineData("fee")]
    [InlineData("fee:confirm")]
    [InlineData("plan")]
    [InlineData("extra")]
    [InlineData("refund")]
    [InlineData("refund:approve")]
    [InlineData("investment")]
    [InlineData("investment:office")]
    [InlineData("service")]
    [InlineData("lead")]
    [InlineData("referral")]
    [InlineData("report")]
    [InlineData("note")]
    public async Task InterestedAdministrator_IsRefused(string subject)
    {
        var (method, url, body) = await SubjectAsync(subject, Central.Id);

        await FailsAsync(await SendAsync(method, url, body, Central.AccessToken), HttpStatusCode.Forbidden, "CONFLICT_OF_INTEREST");

        // The other administrator reaches the command itself, whatever that then says about this bare test row.
        var other = await SendAsync(method, url, body, SecondCentral.AccessToken);
        Assert.DoesNotContain("CONFLICT_OF_INTEREST", await other.Content.ReadAsStringAsync());
        Assert.NotEqual(HttpStatusCode.MethodNotAllowed, other.StatusCode);
    }

    [Fact(DisplayName = "An administrator still runs their own listing as its owner, but not a listing of their own office's member")]
    public async Task OwnerEndpoints_KeepTheOwnersRight()
    {
        var own = await PropertyAsync(Central.Id, Damascus);
        await OkAsync(await PostAsync($"/api/properties/{own}/unpublish", new { }), HttpStatusCode.NoContent);

        var related = await PropertyAsync(await OwnerAsync(), Damascus, await AgencyAsync(Central.Id, Homs));
        await FailsAsync(await PostAsync($"/api/properties/{related}/unpublish", new { }), HttpStatusCode.Forbidden, "CONFLICT_OF_INTEREST");
        Assert.True(await IsPublishedAsync(related));
    }

    [Fact(DisplayName = "A request is not sent to an office the administrator has an interest in")]
    public async Task Redistribute_ToOwnOffice_IsRefused()
    {
        var lead = await RowAsync<PublicLead>(("ReferenceCode", "RQ-TEST02"), ("GovernorateId", Damascus));
        var office = await AgencyAsync(Central.Id, Damascus);
        await FailsAsync(await PostAsync($"/api/admin/leads/{lead}/redistribute", new { agencyIds = new[] { office } }), HttpStatusCode.Forbidden, "CONFLICT_OF_INTEREST");
    }

    [Fact(DisplayName = "An administrator does not make themselves a service provider")]
    public async Task CreatingOwnProvider_IsRefused()
    {
        var body = new { userId = Central.Id, displayName = "Own firm", approvedCategories = new[] { "Cleaning" }, coverageGovernorateIds = new[] { Damascus } };
        await FailsAsync(await PostAsync("/api/ServiceProviders", body), HttpStatusCode.Forbidden, "CONFLICT_OF_INTEREST");
    }

    [Fact(DisplayName = "An account that was made a central administrator for the occasion gives no second approval")]
    public async Task FreshAdministrator_IsNoSecondApprover()
    {
        var helper = await Factory.SeedUserAsync("helper", "User");
        await OkAsync(await PostAsync($"/api/admin/users/{helper.Id}/roles/Admin", new { }));
        await EnrolAsync(helper.Id);
        var assignment = await AssignAsync((await Factory.SeedUserAsync("province", "User")).Id, Damascus);
        var request = await OkAsync(await OpenAccessAsync(assignment), HttpStatusCode.Created);

        await FailsAsync(await ApproveAccessAsync(request, await TokenAsync(helper.Id)), HttpStatusCode.Forbidden, "APPROVER_TOO_NEW");

        // Eight days later the other administrators have had their time to object.
        await DbAsync(db => db.AuditLogs.Where(l => l.Action == "RoleChanged" || l.NewValue!.Contains(helper.Id.ToString()))
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.Timestamp, l => l.Timestamp.AddDays(-8))));
        await OkAsync(await ApproveAccessAsync(request, await TokenAsync(helper.Id)));
    }

    [Fact(DisplayName = "An investment of a suspended office leaves the site, cannot be published, and comes back with the office")]
    public async Task SuspendedOffice_OffersNoInvestment()
    {
        var owner = await OwnerAsync();
        var office = await AgencyAsync(owner, Damascus);
        var admin = await ProvinceAdminAsync(Damascus);
        var live = await Factory.SeedInvestmentProjectAsync(await PropertyAsync(owner, Homs), owner, InvestmentProjectStatus.Published, offeringAgencyId: office);
        var paused = await Factory.SeedInvestmentProjectAsync(await PropertyAsync(owner, Homs), owner, InvestmentProjectStatus.Suspended, offeringAgencyId: office);
        await OkAsync(await GetAsync($"/api/investments/projects/{live}"));

        await OkAsync(await PostAsync($"/api/provincial/agencies/{office}/suspend", Command(await VersionOfAsync<Domain.Agencies.Entities.Agency>(office)), admin.Token));

        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync($"/api/investments/projects/{live}")).StatusCode);
        Assert.DoesNotContain(live.ToString(), await (await GetAsync("/api/investments/projects")).Content.ReadAsStringAsync());
        await OkAsync(await PostAsync($"/api/admin/investments/projects/{paused}/resume", new { }), HttpStatusCode.Conflict);
        Assert.Equal(InvestmentProjectStatus.Suspended, await DbAsync(db => db.InvestmentProjects.Where(p => p.Id == paused).Select(p => p.Status).SingleAsync()));

        await OkAsync(await PostAsync($"/api/provincial/agencies/{office}/reactivate", Command(await VersionOfAsync<Domain.Agencies.Entities.Agency>(office), "ISSUE_RESOLVED"), admin.Token));
        await OkAsync(await GetAsync($"/api/investments/projects/{live}"));
    }

    [Fact(DisplayName = "Saving a published listing does not wait for the office row, so it cannot deadlock with a suspension")]
    public async Task EditingAPublishedListing_DoesNotLockTheOffice()
    {
        var owner = await OwnerAsync();
        var office = await AgencyAsync(owner, Damascus);
        var listing = await PropertyAsync(owner, Damascus, office);

        await DbAsync(async suspension =>
        {
            await using var first = await suspension.Database.BeginTransactionAsync();
            await suspension.Database.ExecuteSqlAsync($"""SELECT 1 FROM "Agencies" WHERE "Id" = {office} FOR UPDATE""");
            await DbAsync(async edit =>
            {
                await using var second = await edit.Database.BeginTransactionAsync();
                await edit.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '2s'");
                // Every column is written, as the update handler does.
                return await edit.Properties.Where(p => p.Id == listing).ExecuteUpdateAsync(s =>
                    s.SetProperty(p => p.IsPublished, true).SetProperty(p => p.AgencyId, office).SetProperty(p => p.Title, "Edited"));
            });
            return 0;
        });
    }

    [Fact(DisplayName = "The owner hides a listing while an administrator lifts its restriction: one of the two has to look again")]
    public async Task OwnerHidAndLift_DoNotOverwriteEachOther()
    {
        var listing = await PropertyAsync(await OwnerAsync(), Damascus);
        await OkAsync(await HideAsync(listing, (await ProvinceAdminAsync(Damascus)).Token));

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => DbAsync(async owner =>
        {
            var seenByOwner = await owner.AdministrativeRestrictions.SingleAsync(r => r.PropertyId == listing);
            await DbAsync(async administrator =>
            {
                administrator.Entry(await administrator.AdministrativeRestrictions.SingleAsync(r => r.PropertyId == listing))
                    .Property(r => r.LiftedAt).CurrentValue = DateTime.UtcNow;
                return await administrator.SaveChangesAsync();
            });
            owner.Entry(seenByOwner).Property(r => r.WasPublishedBefore).CurrentValue = false;
            return await owner.SaveChangesAsync();
        }));
    }
}
