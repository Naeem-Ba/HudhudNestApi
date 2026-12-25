using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using HudhudNestApi.Application.Agencies.Interfaces;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Audit.Entities;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Moderation.Entities;
using HudhudNestApi.Domain.Moderation.Enums;
using HudhudNestApi.Infrastructure.Administration;
using HudhudNestApi.Infrastructure.Audit;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.RegionalAdministration;

/// <summary>Section 20: jurisdiction, reversal, the older central paths, and what the database itself refuses.</summary>
public sealed class CentralAndHistoryTests : RegionalTestBase
{
    private object Move(uint version, int governorate) =>
        new { expectedVersion = version, governorateId = governorate, evidence = "OwnerDocument", reasonCode = "WRONG_LOCATION", reason = Reason };

    private async Task<HttpResponseMessage> RelocateAsync(Guid id, int to) => await PostAsync(
        $"/api/admin/regional/jurisdiction/Property/{id}/relocate", Move(await VersionOfAsync<Property>(id), to));

    private Task<HttpResponseMessage> OwnerMovesAsync(SeededUser owner, Guid id, int to) =>
        SendAsync(HttpMethod.Put, $"/api/properties/{id}", new { governorateId = to }, owner.AccessToken);

    private Task<List<JurisdictionChange>> HistoryAsync(Guid propertyId) => DbAsync(db =>
        db.JurisdictionChanges.AsNoTracking().Where(j => j.PropertyId == propertyId).OrderBy(j => j.OccurredAt).ToListAsync());

    // ── Jurisdiction ─────────────────────────────────────────────────────

    [Fact(DisplayName = "LC-03/LC-04: the owner cannot move a hidden listing away; central can, and the move neither publishes nor frees it")]
    public async Task HiddenListing_CannotEscape()
    {
        var (damascus, homs) = (await ProvinceAdminAsync(Damascus), await ProvinceAdminAsync(Homs));
        var owner = await Factory.SeedUserAsync("owner", "User");
        var id = await PropertyAsync(owner.Id, Damascus);
        await OkAsync(await HideAsync(id, damascus.Token));

        await FailsAsync(await OwnerMovesAsync(owner, id, Homs), HttpStatusCode.Conflict, "RESOURCE_LOCATION_LOCKED");
        Assert.Equal(Damascus, await DbAsync(db => db.Properties.Where(p => p.Id == id).Select(p => p.GovernorateId).SingleAsync()));

        await OkAsync(await RelocateAsync(id, Homs));
        Assert.False(await IsPublishedAsync(id));
        Assert.True(await DbAsync(db => db.AdministrativeRestrictions.AnyAsync(r => r.PropertyId == id && r.LiftedAt == null)));
        await FailsAsync(await GetAsync($"/api/provincial/listings/property/{id}", damascus.Token), HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
        await OkAsync(await GetAsync($"/api/provincial/listings/property/{id}", homs.Token));

        // The new governorate reads that a decision exists, not what the other one wrote.
        var text = await (await GetAsync($"/api/provincial/listings/property/{id}", homs.Token)).Content.ReadAsStringAsync();
        Assert.Contains("listings.hide", text);
        Assert.DoesNotContain(Reason, text);

        var draft = await PropertyAsync(owner.Id, Damascus, published: false);
        await OkAsync(await RelocateAsync(draft, Homs));
        Assert.False(await IsPublishedAsync(draft));
    }

    [Fact(DisplayName = "Every change of governorate leaves a row, whoever made it; an ordinary owner may still correct one")]
    public async Task MovesAreRecorded()
    {
        var owner = await Factory.SeedUserAsync("owner", "User");
        var id = await PropertyAsync(owner.Id, Damascus);
        await OkAsync(await OwnerMovesAsync(owner, id, Homs), HttpStatusCode.NoContent);
        await OkAsync(await RelocateAsync(id, Aleppo));
        var history = await HistoryAsync(id);
        Assert.Equal([(Damascus, Homs, JurisdictionChangeActor.Owner), (Homs, Aleppo, JurisdictionChangeActor.Central)],
            history.Select(j => (j.FromGovernorateId!.Value, j.ToGovernorateId!.Value, j.ActorKind)));

        await FailsAsync(await RelocateAsync(id, 99999), HttpStatusCode.Conflict, "UNKNOWN_GOVERNORATE");
        await FailsAsync(await PostAsync($"/api/admin/regional/unassigned/Property/{id}/classify", Move(await VersionOfAsync<Property>(id), Homs)), HttpStatusCode.Conflict, "ALREADY_CLASSIFIED");
    }

    [Fact(DisplayName = "LC-08: an open serious report holds the listing where it is, and an office cannot move after a decision")]
    public async Task OpenMatters_HoldTheLocation()
    {
        var owner = await Factory.SeedUserAsync("owner", "User");
        var id = await PropertyAsync(owner.Id, Damascus);
        await ReportAsync(await OwnerAsync(), id, ListingReportReason.Fraud);
        await FailsAsync(await OwnerMovesAsync(owner, id, Homs), HttpStatusCode.Conflict, "RESOURCE_LOCATION_LOCKED");

        var agency = await AgencyAsync(owner.Id, Damascus, AgencyApprovalStatus.Pending);
        await OkAsync(await PostAsync($"/api/admin/regional/agencies/{agency}/approve", new { expectedVersion = await VersionOfAsync<Agency>(agency) }));
        foreach (var to in new int?[] { Homs, null })
            await Assert.ThrowsAsync<Application.Common.Exceptions.ConflictException>(() => DbAsync(async db =>
            {
                (await db.Agencies.SingleAsync(a => a.Id == agency)).GovernorateId = to;
                return await db.SaveChangesAsync();
            }));
    }

    [Fact(DisplayName = "LC-10: an owner's move and an administrator's hide at the same moment never both take effect")]
    public async Task MoveAgainstHide()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var owner = await Factory.SeedUserAsync("owner", "User");
        for (var i = 0; i < 25; i++)
        {
            var id = await PropertyAsync(owner.Id, Damascus);
            var body = Command(await VersionOfAsync<Property>(id));
            var answers = await Task.WhenAll(
                PostAsync($"/api/provincial/listings/property/{id}/hide", body, admin.Token), OwnerMovesAsync(owner, id, Homs));
            var (hidden, moved) = (answers[0].StatusCode == HttpStatusCode.OK, answers[1].StatusCode == HttpStatusCode.NoContent);
            Assert.False(hidden && moved, $"Round {i}: both succeeded.");
            Assert.All(answers, a => Assert.True((int)a.StatusCode < 500, $"Round {i}: {(int)a.StatusCode}"));
            var row = await DbAsync(db => db.Properties.AsNoTracking().SingleAsync(p => p.Id == id));
            Assert.Equal(moved ? Homs : Damascus, row.GovernorateId);
            Assert.Equal(hidden, row.TakenDownAt is not null);
        }
    }

    // ── Reversal ─────────────────────────────────────────────────────────

    [Fact(DisplayName = "AU-02: a reversal is a new row; the original stays byte for byte, and can be reversed only once")]
    public async Task Reversal()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var id = await PropertyAsync(await OwnerAsync(), Damascus);
        var decision = (await OkAsync(await HideAsync(id, admin.Token))).GetProperty("decisionId").GetGuid();
        Task<string> RowAsync() => DbAsync(db => db.Database.SqlQuery<string>($"""SELECT row_to_json(d)::text AS "Value" FROM "AdministrativeDecisions" d WHERE "Id" = {decision}""").SingleAsync());
        var before = await RowAsync();

        var body = new { reasonCode = "MISTAKE", reason = Reason };
        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => PostAsync($"/api/admin/regional/decisions/{decision}/reverse", body)));
        Assert.Single(answers, a => a.StatusCode == HttpStatusCode.OK);
        foreach (var answer in answers.Where(a => a.StatusCode != HttpStatusCode.OK))
            await FailsAsync(answer, HttpStatusCode.Conflict, "DECISION_ALREADY_REVERSED");
        Assert.Equal(before, await RowAsync());
        Assert.True(await IsPublishedAsync(id));
        Assert.Equal(1, await DbAsync(db => db.AdministrativeDecisions.CountAsync(d => d.OverridesDecisionId == decision)));

        // Overtaken by a later decision: nothing to reverse any more.
        var second = (await OkAsync(await HideAsync(id, admin.Token))).GetProperty("decisionId").GetGuid();
        await OkAsync(await RestoreAsync(id, admin.Token));
        await FailsAsync(await PostAsync($"/api/admin/regional/decisions/{second}/reverse", body), HttpStatusCode.Conflict, "DECISION_SUPERSEDED");
    }

    // ── Older paths ──────────────────────────────────────────────────────

    [Fact(DisplayName = "LC-06: a renewed plan does not bring back a listing an administrator hid meanwhile")]
    public async Task PlanRenewal_DoesNotLiftADecision()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var owner = await OwnerAsync();
        var agency = await AgencyAsync(owner, Damascus);
        var (held, free) = (await PropertyAsync(owner, Damascus, agency), await PropertyAsync(owner, Damascus, agency));
        await Factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<Infrastructure.Persistence.AppDbContext>();
            var restrictions = services.GetRequiredService<AdministrativeRestrictionService>();
            foreach (var p in await db.Properties.Where(p => p.AgencyId == agency).ToListAsync())
                await restrictions.ImposeSystemAsync(ListingHandle.For(p), "AGENCY_PLAN_EXPIRED", CancellationToken.None);
            await db.SaveChangesAsync();
        });
        await OkAsync(await HideAsync(held, admin.Token)); // Already off the site, and still decidable.
        await Factory.InScopeAsync(async services =>
        {
            await services.GetRequiredService<IAgencyListingVisibility>().RestoreForRenewedOwnerAsync(owner);
            await services.GetRequiredService<Infrastructure.Persistence.AppDbContext>().SaveChangesAsync();
        });
        Assert.True(await IsPublishedAsync(free));
        Assert.False(await IsPublishedAsync(held));
        await OkAsync(await RestoreAsync(held, admin.Token));
        Assert.True(await IsPublishedAsync(held));
    }

    [Fact(DisplayName = "Disabling and enabling an account never lifts an administrator's decision")]
    public async Task AccountSwitch_DoesNotLiftADecision()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var owner = await OwnerAsync();
        var (held, free) = (await PropertyAsync(owner, Damascus), await PropertyAsync(owner, Damascus));
        await OkAsync(await HideAsync(held, admin.Token));
        Assert.Equal(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, $"/api/admin/users/{owner}", null, Central.AccessToken)).StatusCode);
        Assert.False(await IsPublishedAsync(free));
        // While the account is disabled, lifting the decision must not publish its listing either.
        await OkAsync(await RestoreAsync(held, admin.Token));
        Assert.False(await IsPublishedAsync(held));
        await OkAsync(await PostAsync($"/api/admin/users/{owner}/enable", new { reason = Reason }));
        Assert.True(await IsPublishedAsync(free));
        Assert.True(await IsPublishedAsync(held));
    }

    [Fact(DisplayName = "A take-down written by an older API version is protected like a new one")]
    public async Task LegacyTakeDown_IsCentral()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var owner = await Factory.SeedUserAsync("owner", "User");
        var id = await PropertyAsync(owner.Id, Damascus);
        await DbAsync(async db => { (await db.Properties.SingleAsync(p => p.Id == id)).TakeDown(Central.Id, "An old reason"); return await db.SaveChangesAsync(); });
        Assert.Equal(0, await DbAsync(db => db.AdministrativeRestrictions.CountAsync()));

        await FailsAsync(await RestoreAsync(id, admin.Token), HttpStatusCode.Conflict, "DECISION_BY_CENTRAL_ADMIN");
        await FailsAsync(await OwnerMovesAsync(owner, id, Homs), HttpStatusCode.Conflict, "RESOURCE_LOCATION_LOCKED");
        await OkAsync(await PostAsync($"/api/admin/properties/{id}/restore", new { reason = Reason }));
        Assert.True(await IsPublishedAsync(id));
    }

    [Fact(DisplayName = "What an older API version brought back does not keep its old restriction, and can be taken down again")]
    public async Task RestoredByOldVersion_CanBeTakenDownAgain()
    {
        var listing = await PropertyAsync(await OwnerAsync(), Damascus);
        var provider = await ProviderAsync(await OwnerAsync(), Damascus, Damascus);
        var (hide, suspend) = ($"/api/admin/properties/{listing}/take-down", $"/api/admin/service-providers/{provider}/suspend");
        await OkAsync(await PostAsync(hide, new { reason = Reason }));
        await OkAsync(await PostAsync(suspend, new { reason = Reason }));

        // The old version changes the item itself and knows nothing about restriction rows.
        await DbAsync(async db =>
        {
            (await db.Properties.SingleAsync(p => p.Id == listing)).RestoreFromTakeDown();
            (await db.ServiceProviders.SingleAsync(p => p.Id == provider)).Reactivate(DateTime.UtcNow);
            return await db.SaveChangesAsync();
        });

        await OkAsync(await PostAsync(hide, new { reason = Reason }));
        await OkAsync(await PostAsync(suspend, new { reason = Reason }));
        Assert.False(await IsPublishedAsync(listing));
        Assert.Equal(2, await DbAsync(db => db.AdministrativeRestrictions.CountAsync(r => r.LiftedAt == null)));
        Assert.Equal(2, await DbAsync(db => db.AdministrativeRestrictions.CountAsync(r => r.LiftedAt != null)));
    }

    [Fact(DisplayName = "Acting on a report centrally is one transaction: listing, report event and decision")]
    public async Task ReportTakeDown_IsOneDecision()
    {
        var id = await PropertyAsync(await OwnerAsync(), Damascus);
        var report = await ReportAsync(await OwnerAsync(), id);
        await OkAsync(await PostAsync($"/api/admin/listing-reports/{report}/take-down-listing", new { reason = Reason }));
        Assert.False(await IsPublishedAsync(id));
        Assert.Equal(1, await DbAsync(db => db.AdministrativeDecisions.CountAsync(d => d.ResourceId == id && d.Action == "listings.hide")));
        Assert.Equal(1, await DbAsync(db => db.ListingReportEvents.CountAsync(e => e.ReportId == report && e.Type == ListingReportEventType.ListingTakenDown)));
    }

    [Fact(DisplayName = "LC-05: a serious report opens a case with a deadline; after it passes, central administration sees it")]
    public async Task OverdueCase_ReachesCentral()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var id = await PropertyAsync(await OwnerAsync(), Damascus);
        var reporter = await Factory.SeedUserAsync("reporter", "User");
        var sent = await PostAsync("/api/listing-reports", new { propertyId = id, reason = "Fraud", details = "These photos belong to another flat." }, reporter.AccessToken);
        Assert.True(sent.IsSuccessStatusCode, await sent.Content.ReadAsStringAsync());

        var item = Assert.Single((await OkAsync(await GetAsync("/api/provincial/moderation/cases", admin.Token))).GetProperty("items").EnumerateArray());
        Assert.Equal(id, item.GetProperty("resourceId").GetGuid());
        Assert.Equal(0, Total(await OkAsync(await GetAsync("/api/admin/regional/queues/central"))));
        Clock.Offset = TimeSpan.FromDays(6);
        // The codes were verified "days ago" for this clock; both tokens only read here.
        Assert.Equal(1, Total(await OkAsync(await GetAsync("/api/admin/regional/queues/central"))));
        Assert.Equal(1, (await OkAsync(await GetAsync("/api/provincial/dashboard", admin.Token))).GetProperty("overdueCases").GetInt32());
        Assert.True(await IsPublishedAsync(id)); // A case never hides anything.
    }

    // ── What the database refuses ────────────────────────────────────────

    [Fact(DisplayName = "DB-07: PostgreSQL refuses to change or delete the history")]
    public async Task HistoryIsAppendOnly()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var owner = await Factory.SeedUserAsync("owner", "User");
        var id = await PropertyAsync(owner.Id, Damascus);
        await OkAsync(await OwnerMovesAsync(owner, id, Homs), HttpStatusCode.NoContent);
        await OkAsync(await RelocateAsync(id, Damascus));
        await OkAsync(await HideAsync(id, admin.Token));
        foreach (var sql in new[]
        {
            """UPDATE "AdministrativeDecisions" SET "Action" = 'x'""", """DELETE FROM "AdministrativeDecisions" """,
            """UPDATE "JurisdictionChanges" SET "ReasonCode" = 'x'""", """DELETE FROM "JurisdictionChanges" """,
            """UPDATE "AdministrativeDecisionReasons" SET "ReasonText" = 'reworded'""", """DELETE FROM "AdministrativeDecisionReasons" """,
        })
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => DbAsync(db => db.Database.ExecuteSqlRawAsync(sql)));
            Assert.Equal("23001", error.SqlState);
        }
        // The one permitted change: blanking the words, with a date.
        Assert.True(await DbAsync(db => db.Database.ExecuteSqlRawAsync("""UPDATE "AdministrativeDecisionReasons" SET "ReasonText" = NULL, "RedactedAt" = now()""")) > 0);
    }

    [Fact(DisplayName = "DB-08: a province decision about another governorate, or about none, cannot be stored at all")]
    public async Task OutOfScopeDecision_CannotBeStored()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        foreach (var governorate in new int?[] { Homs, null })
        {
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => DbAsync(db =>
            {
                db.AdministrativeDecisions.Add(AdministrativeDecision.Record(Guid.NewGuid(), admin.Id, "ProvinceAdmin", admin.AssignmentId, Damascus,
                    "listings.hide", AdministrativeResourceType.Property, Guid.NewGuid(), governorate, "{}", "{}", "SAFETY", "test", DecisionSource.ProvincialApi, DateTime.UtcNow));
                return db.SaveChangesAsync();
            }));
            Assert.Equal("CK_AdminDecision_ProvinceScope", ((PostgresException)error.InnerException!).ConstraintName);
        }
    }

    [Fact(DisplayName = "AU-04: the retention sweep removes old sign-ins and leaves every record of an administrator's decision")]
    public async Task Retention_KeepsDecisions()
    {
        string[] kept = [AuditActions.RoleChanged, AuditActions.UserDisabled, AuditActions.ListingTakenDownByAdmin, AuditActions.AdministrativeDecisionRecorded];
        await DbAsync(db =>
        {
            foreach (var action in kept.Append(AuditActions.Login))
                db.AuditLogs.Add(new AuditLog { UserId = Central.Id, Action = action, Timestamp = DateTime.UtcNow.AddYears(-3) });
            return db.SaveChangesAsync();
        });

        await Factory.InScopeAsync(services =>
        {
            var configuration = new ConfigurationBuilder()
                .AddConfiguration(services.GetRequiredService<IConfiguration>())
                .AddInMemoryCollection(new Dictionary<string, string?> { ["AuditLogRetention:RetentionDays"] = "30" })
                .Build();
            var sweep = new AuditLogRetentionHostedService(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System, configuration,
                services.GetRequiredService<IHostEnvironment>(), NullLogger<AuditLogRetentionHostedService>.Instance);
            return sweep.SweepAsync(CancellationToken.None);
        });

        var cutoff = DateTime.UtcNow.AddYears(-1);
        var left = await DbAsync(db => db.AuditLogs.Where(a => a.Timestamp < cutoff).Select(a => a.Action).ToListAsync());
        Assert.Equal(kept.Order(), left.Order());
    }

    [Fact(DisplayName = "Every list of both surfaces answers with the item in it, and the overview counts it")]
    public async Task EveryList_Answers()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var owner = await OwnerAsync();
        var property = await PropertyAsync(owner, Damascus);
        await AgencyAsync(owner, Damascus, AgencyApprovalStatus.Pending);
        await ProviderAsync(await OwnerAsync(), Damascus, Damascus);
        await ApplicationAsync(await OwnerAsync(), Damascus, Damascus);
        await ReportAsync(await OwnerAsync(), property);
        await PropertyAsync(owner, null);
        await OkAsync(await HideAsync(property, admin.Token));
        await DbAsync(db =>
        {
            db.ModerationCases.Add(ModerationCase.Open(new(AdministrativeResourceType.Property, property), "REPORT", ModerationRiskTier.High, 80, "[]", "test",
                DateTime.UtcNow.AddHours(-1), DateTime.UtcNow));
            return db.SaveChangesAsync();
        });
        await OkAsync(await OpenAccessAsync(await AssignAsync(await OwnerAsync(), 3)), HttpStatusCode.Created);

        foreach (var url in new[] { "moderation/cases", "listings", "agencies", "service-providers", "provider-applications", "listing-reports", "decisions" })
            Assert.True((await OkAsync(await GetAsync($"/api/provincial/{url}", admin.Token))).GetProperty("total").GetInt32() > 0, url);
        foreach (var url in new[] { "assignments", "access-requests", "queues/central", "unassigned?type=Property", "decisions", "agencies" })
            Assert.True((await OkAsync(await GetAsync($"/api/admin/regional/{url}"))).GetProperty("total").GetInt32() > 0, url);
        await OkAsync(await GetAsync("/api/admin/regional/referrals"));

        var row = (await OkAsync(await GetAsync("/api/admin/regional/overview"))).EnumerateArray().Single(g => g.GetProperty("governorateId").GetInt32() == Damascus);
        Assert.Equal((1, 1, 1, 1), (row.GetProperty("openCases").GetInt32(), row.GetProperty("overdueCases").GetInt32(),
            row.GetProperty("openReports").GetInt32(), row.GetProperty("pendingAgencies").GetInt32()));
        Assert.Equal(admin.AssignmentId, row.GetProperty("active").GetProperty("id").GetGuid());
    }

    [Fact(DisplayName = "AU-03: every stored decision names who, what, why and when, and carries no contact data")]
    public async Task DecisionsAreComplete()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var owner = await OwnerAsync();
        var id = await PropertyAsync(owner, Damascus);
        var agency = await AgencyAsync(owner, Damascus, AgencyApprovalStatus.Pending);
        var application = await ApplicationAsync(await OwnerAsync(), Damascus, Damascus);
        await OkAsync(await HideAsync(id, admin.Token));
        await OkAsync(await RestoreAsync(id, admin.Token));
        await OkAsync(await PostAsync($"/api/provincial/agencies/{agency}/reject", Command(await VersionOfAsync<Agency>(agency), "INVALID_LICENSE"), admin.Token));
        await OkAsync(await PostAsync($"/api/provincial/provider-applications/{application}/request-info",
            Command(await VersionOfAsync<Domain.Services.Entities.ServiceProviderApplication>(application), "INFORMATION_NEEDED"), admin.Token));
        await OkAsync(await PostAsync($"/api/admin/properties/{id}/take-down", new { reason = Reason }));

        foreach (var d in await DbAsync(db => db.AdministrativeDecisions.AsNoTracking().ToListAsync()))
        {
            Assert.NotEqual(Guid.Empty, d.ActorUserId);
            Assert.NotEmpty(d.ReasonCode);
            Assert.False(string.IsNullOrWhiteSpace(d.CorrelationId), d.Action);
            Assert.True(d.OccurredAt > DateTime.UtcNow.AddMinutes(-5));
            Assert.DoesNotContain("@", d.PreviousState + d.NewState);
            Assert.DoesNotContain("+963", d.PreviousState + d.NewState);
            Assert.NotEqual(JsonValueKind.Undefined, JsonDocument.Parse(d.NewState).RootElement.ValueKind);
        }
    }
}
