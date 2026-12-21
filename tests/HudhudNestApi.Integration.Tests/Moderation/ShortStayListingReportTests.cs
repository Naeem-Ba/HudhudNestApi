using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Moderation;
using HudhudNestApi.Domain.Listings.Enums;
using HudhudNestApi.Domain.Moderation.Enums;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Investments;
using HudhudNestApi.Integration.Tests.TestInfrastructure;

namespace HudhudNestApi.Integration.Tests.Moderation;

/// <summary>
/// The one listing-report system also takes short stays: the same endpoint, the same rules and the same admin queue,
/// with every report carrying the kind of listing it is about. Real HTTP, real tokens, real Postgres.
/// </summary>
[Trait("Category", "Integration")]
[Trait("Feature", "ShortStay")]
public sealed class ShortStayListingReportTests : IAsyncLifetime
{
    private const string Admin = "Admin";
    private readonly InvestmentApiTestFactory _factory = new();

    public async Task InitializeAsync() => await _factory.PrepareDatabaseAsync();

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"expected {(int)expected}, got {(int)response.StatusCode}: {body}");
        return string.IsNullOrWhiteSpace(body) ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static Task<HttpResponseMessage> ReportStay(HttpClient client, Guid listingId, string reason = "Fraud",
        string? details = "The host asked me to pay outside the platform.", Guid? clientRequestId = null) =>
        client.PostAsJsonAsync("/api/listing-reports", new { listingKind = "ShortStay", listingId, reason, details, clientRequestId });

    private static Task<HttpResponseMessage> ReportProperty(HttpClient client, Guid propertyId, string reason = "Fraud",
        string? details = "The owner asked me to transfer a deposit before any viewing.") =>
        client.PostAsJsonAsync("/api/listing-reports", new { propertyId, reason, details });

    private Task<HttpResponseMessage> AdminPost(SeededUser admin, Guid reportId, string action, object body) =>
        _factory.AuthedClient(admin.AccessToken).PostAsJsonAsync($"/api/admin/listing-reports/{reportId}/{action}", body);

    private async Task<(SeededUser Host, SeededUser Reporter, SeededUser Admin, Guid StayId)> SeedAsync(string title = "Sea view flat")
    {
        var host = await _factory.SeedUserAsync("host");
        var reporter = await _factory.SeedUserAsync("reporter");
        var admin = await _factory.SeedUserAsync("admin", Admin);
        var stayId = await _factory.InScopeAsync(s => ShortStaySeed.SeedListingAsync(s, host.Id, title));
        return (host, reporter, admin, stayId);
    }

    [Fact(DisplayName = "A report about a short stay is stored against the short stay and tagged ShortStay")]
    public async Task Submit_StoresShortStayKind()
    {
        var (host, reporter, _, stayId) = await SeedAsync();
        var client = _factory.AuthedClient(reporter.AccessToken);

        var created = await Json(await ReportStay(client, stayId), HttpStatusCode.Created);
        Assert.Equal("ShortStay", created.GetProperty("listingKind").GetString());
        Assert.Equal(stayId, created.GetProperty("propertyId").GetGuid()); // the id of the reported listing
        Assert.Equal("Sea view flat", created.GetProperty("listingTitle").GetString());
        Assert.Equal("Submitted", created.GetProperty("status").GetString());

        await _factory.InScopeAsync(async services =>
        {
            var row = await services.GetRequiredService<AppDbContext>().ListingReports.SingleAsync();
            Assert.Equal(ListingKind.ShortStay, row.ListingKind);
            Assert.Equal(stayId, row.ShortStayListingId);
            Assert.Null(row.PropertyId);
            Assert.Equal(host.Id, row.ListingOwnerId);
            Assert.Equal(reporter.Id, row.ReporterUserId);
            Assert.Equal(ListingReportPriority.High, row.Priority); // Fraud starts High, same policy as for properties
        });

        // It is the reporter's own report, in the reporter's own list.
        var mine = await Json(await client.GetAsync("/api/listing-reports/me"), HttpStatusCode.OK);
        Assert.Equal("ShortStay", Assert.Single(mine.GetProperty("items").EnumerateArray()).GetProperty("listingKind").GetString());
    }

    [Fact(DisplayName = "Reports about a property are unchanged: kind Property, stored against PropertyId")]
    public async Task Submit_Property_StillWorks()
    {
        var owner = await _factory.SeedUserAsync("owner");
        var reporter = await _factory.SeedUserAsync("reporter");
        var propertyId = await _factory.SeedPropertyAsync(owner.Id);

        var created = await Json(await ReportProperty(_factory.AuthedClient(reporter.AccessToken), propertyId), HttpStatusCode.Created);
        Assert.Equal("Property", created.GetProperty("listingKind").GetString());
        Assert.Equal(propertyId, created.GetProperty("propertyId").GetGuid());

        await _factory.InScopeAsync(async services =>
        {
            var row = await services.GetRequiredService<AppDbContext>().ListingReports.SingleAsync();
            Assert.Equal(ListingKind.Property, row.ListingKind);
            Assert.Equal(propertyId, row.PropertyId);
            Assert.Null(row.ShortStayListingId);
        });
    }

    [Fact(DisplayName = "An id is only looked up in the table its kind names: a short-stay id as a property (and back) is 404")]
    public async Task WrongKind_IsNotFound()
    {
        var (_, reporter, _, stayId) = await SeedAsync();
        var owner = await _factory.SeedUserAsync("owner");
        var propertyId = await _factory.SeedPropertyAsync(owner.Id);
        var client = _factory.AuthedClient(reporter.AccessToken);

        await Json(await ReportProperty(client, stayId), HttpStatusCode.NotFound);
        await Json(await ReportStay(client, propertyId), HttpStatusCode.NotFound);
        await Json(await ReportStay(client, Guid.NewGuid()), HttpStatusCode.NotFound);

        await _factory.InScopeAsync(async services =>
            Assert.Equal(0, await services.GetRequiredService<AppDbContext>().ListingReports.CountAsync()));
    }

    [Fact(DisplayName = "A property and a short stay with the same id keep separate reports, duplicates and open-report checks")]
    public async Task SameId_InBothTables_NeverCollides()
    {
        var host = await _factory.SeedUserAsync("host");
        var reporter = await _factory.SeedUserAsync("reporter");
        var shared = Guid.NewGuid();
        await _factory.InScopeAsync(s => ShortStaySeed.SeedPropertyAsync(s, host.Id, shared));
        await _factory.InScopeAsync(s => ShortStaySeed.SeedListingAsync(s, host.Id, forcedId: shared));
        var client = _factory.AuthedClient(reporter.AccessToken);

        // An open report on the property does not count as an open report on the short stay.
        await Json(await ReportProperty(client, shared), HttpStatusCode.Created);
        var open = await Json(await client.GetAsync($"/api/listing-reports/me/open?propertyId={shared}&listingKind=ShortStay"), HttpStatusCode.OK);
        Assert.False(open.GetProperty("hasOpenReport").GetBoolean());

        await Json(await ReportStay(client, shared, "FakePhotos", "The photos are of another building."), HttpStatusCode.Created);

        foreach (var kind in new[] { "Property", "ShortStay" })
        {
            var status = await Json(await client.GetAsync($"/api/listing-reports/me/open?propertyId={shared}&listingKind={kind}"), HttpStatusCode.OK);
            Assert.True(status.GetProperty("hasOpenReport").GetBoolean());
        }

        // The duplicate rule still holds inside each kind.
        Assert.Equal(HttpStatusCode.Conflict, (await ReportStay(client, shared, "Duplicate")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await ReportProperty(client, shared, "Duplicate")).StatusCode);
    }

    [Fact(DisplayName = "Rules for a short stay: own listing 409, duplicate open 409, replay returns the first, same reason waits, unpublished or deleted 404, anonymous 401")]
    public async Task Rules()
    {
        var (host, reporter, admin, stayId) = await SeedAsync();
        var client = _factory.AuthedClient(reporter.AccessToken);

        var own = await Json(await ReportStay(_factory.AuthedClient(host.AccessToken), stayId), HttpStatusCode.Conflict);
        Assert.Equal(ListingReportErrorCodes.OwnListing, own.GetProperty("code").GetString());

        var dialog = Guid.NewGuid();
        var first = await Json(await ReportStay(client, stayId, clientRequestId: dialog), HttpStatusCode.Created);
        var replay = await Json(await ReportStay(client, stayId, clientRequestId: dialog), HttpStatusCode.OK);
        Assert.Equal(first.GetProperty("id").GetGuid(), replay.GetProperty("id").GetGuid());

        var again = await Json(await ReportStay(client, stayId, "FakePhotos"), HttpStatusCode.Conflict);
        Assert.Equal(ListingReportErrorCodes.AlreadyOpen, again.GetProperty("code").GetString());

        // After the admin closes it, the same reason waits (same policy as for properties).
        await Json(await AdminPost(admin, first.GetProperty("id").GetGuid(), "close", new { outcome = "NoViolation", note = "Looks genuine." }), HttpStatusCode.OK);
        var sameReason = await Json(await ReportStay(client, stayId, "Fraud"), HttpStatusCode.Conflict);
        Assert.Equal(ListingReportErrorCodes.RecentlyReviewed, sameReason.GetProperty("code").GetString());

        // A stay nobody can open cannot be reported.
        var draft = await _factory.InScopeAsync(s => ShortStaySeed.SeedListingAsync(s, host.Id, published: false));
        await Json(await ReportStay(client, draft), HttpStatusCode.NotFound);
        var deleted = await _factory.InScopeAsync(s => ShortStaySeed.SeedListingAsync(s, host.Id));
        await _factory.InScopeAsync(s => ShortStaySeed.SoftDeleteAsync(s, deleted, host.Id));
        await Json(await ReportStay(client, deleted), HttpStatusCode.NotFound);

        Assert.Equal(HttpStatusCode.Unauthorized, (await ReportStay(_factory.CreateClient(), stayId)).StatusCode);
    }

    [Fact(DisplayName = "Validation for a short stay: details too short, missing or too long, bad reason, empty id and unknown kind are 422")]
    public async Task Validation()
    {
        var (_, reporter, _, stayId) = await SeedAsync();
        var client = _factory.AuthedClient(reporter.AccessToken);

        await Json(await ReportStay(client, stayId, "Other", details: "short"), HttpStatusCode.UnprocessableEntity);
        await Json(await ReportStay(client, stayId, "Other", details: null), HttpStatusCode.UnprocessableEntity);
        await Json(await ReportStay(client, stayId, "Fraud", details: new string('x', 2001)), HttpStatusCode.UnprocessableEntity);
        await Json(await client.PostAsJsonAsync("/api/listing-reports", new { listingKind = "ShortStay", listingId = stayId, reason = 999 }), HttpStatusCode.UnprocessableEntity);
        await Json(await ReportStay(client, Guid.Empty), HttpStatusCode.UnprocessableEntity);
        await Json(await client.PostAsJsonAsync("/api/listing-reports", new { listingKind = 7, listingId = stayId, reason = "Fraud", details = "x" }), HttpStatusCode.UnprocessableEntity);

        await _factory.InScopeAsync(async services =>
            Assert.Equal(0, await services.GetRequiredService<AppDbContext>().ListingReports.CountAsync()));
    }

    [Fact(DisplayName = "The admin queue shows the kind of each report, can filter by it, and the detail names the short stay")]
    public async Task Admin_SeesKind_AndCanFilter()
    {
        var (_, reporter, admin, stayId) = await SeedAsync();
        var owner = await _factory.SeedUserAsync("owner");
        var propertyId = await _factory.SeedPropertyAsync(owner.Id);
        var client = _factory.AuthedClient(reporter.AccessToken);
        var stayReport = await Json(await ReportStay(client, stayId), HttpStatusCode.Created);
        await Json(await ReportProperty(client, propertyId), HttpStatusCode.Created);
        var adminClient = _factory.AuthedClient(admin.AccessToken);

        var all = await Json(await adminClient.GetAsync("/api/admin/listing-reports"), HttpStatusCode.OK);
        Assert.Equal(2, all.GetProperty("total").GetInt32());

        var stays = await Json(await adminClient.GetAsync("/api/admin/listing-reports?listingKind=ShortStay"), HttpStatusCode.OK);
        var stayRow = Assert.Single(stays.GetProperty("items").EnumerateArray());
        Assert.Equal("ShortStay", stayRow.GetProperty("listingKind").GetString());
        Assert.Equal(stayId, stayRow.GetProperty("propertyId").GetGuid());
        Assert.Equal("Sea view flat", stayRow.GetProperty("listingTitle").GetString());
        Assert.Equal(JsonValueKind.Null, stayRow.GetProperty("listingType").ValueKind); // not a sale/rent listing

        var props = await Json(await adminClient.GetAsync("/api/admin/listing-reports?listingKind=Property"), HttpStatusCode.OK);
        var propRow = Assert.Single(props.GetProperty("items").EnumerateArray());
        Assert.Equal("Property", propRow.GetProperty("listingKind").GetString());
        Assert.Equal("ForSale", propRow.GetProperty("listingType").GetString());

        var byListing = await Json(await adminClient.GetAsync($"/api/admin/listing-reports?shortStayListingId={stayId}"), HttpStatusCode.OK);
        Assert.Equal(1, byListing.GetProperty("total").GetInt32());

        var detail = await Json(await adminClient.GetAsync($"/api/admin/listing-reports/{stayReport.GetProperty("id").GetGuid()}"), HttpStatusCode.OK);
        Assert.Equal("ShortStay", detail.GetProperty("summary").GetProperty("listingKind").GetString());
        var listing = detail.GetProperty("listing");
        Assert.Equal("ShortStay", listing.GetProperty("listingKind").GetString());
        Assert.Equal("Published", listing.GetProperty("status").GetString());
        Assert.True(listing.GetProperty("isPubliclyVisible").GetBoolean());
        Assert.Equal(50m, listing.GetProperty("price").GetDecimal());
        Assert.Equal("Damascus", listing.GetProperty("city").GetString());

        var stats = await Json(await adminClient.GetAsync("/api/admin/listing-reports/stats"), HttpStatusCode.OK);
        Assert.Equal(2, stats.GetProperty("total").GetInt32());
    }

    [Fact(DisplayName = "An admin can take a reported short stay down from the report, closing as taken down needs that, and restore reverses it")]
    public async Task Admin_TakeDown_Close_Restore()
    {
        var (host, reporter, admin, stayId) = await SeedAsync();
        var report = await Json(await ReportStay(_factory.AuthedClient(reporter.AccessToken), stayId), HttpStatusCode.Created);
        var reportId = report.GetProperty("id").GetGuid();

        var tooEarly = await Json(await AdminPost(admin, reportId, "close", new { outcome = "ListingTakenDown", note = "Confirmed." }), HttpStatusCode.Conflict);
        Assert.Equal(ListingReportErrorCodes.ListingNotTakenDown, tooEarly.GetProperty("code").GetString());

        var down = await Json(await AdminPost(admin, reportId, "take-down-listing", new { reason = "Payment outside the platform." }), HttpStatusCode.OK);
        Assert.True(down.GetProperty("listing").GetProperty("isTakenDown").GetBoolean());
        Assert.Equal("TakenDown", down.GetProperty("listing").GetProperty("status").GetString());

        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var stay = await db.ShortStayListings.IgnoreQueryFilters().SingleAsync(l => l.Id == stayId);
            Assert.True(stay.IsTakenDown);
            Assert.False(stay.IsPublished);
            Assert.False(stay.IsDeleted); // a report never deletes a listing
            Assert.Equal("Payment outside the platform.", stay.TakenDownReason);
            Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.UserId == admin.Id && a.Action == HudhudNestApi.Domain.Audit.Constants.AuditActions.ShortStayListingTakenDownByAdmin));
        });

        // A second take-down is refused, not repeated.
        Assert.Equal(HttpStatusCode.Conflict, (await AdminPost(admin, reportId, "take-down-listing", new { reason = "again" })).StatusCode);

        var closed = await Json(await AdminPost(admin, reportId, "close", new { outcome = "ListingTakenDown", note = "Confirmed." }), HttpStatusCode.OK);
        Assert.Equal("Resolved", closed.GetProperty("summary").GetProperty("status").GetString());

        await Json(await AdminPost(admin, reportId, "reopen", new { reason = "Appeal." }), HttpStatusCode.OK);
        var restored = await Json(await AdminPost(admin, reportId, "restore-listing", new { reason = "Documents checked." }), HttpStatusCode.OK);
        Assert.False(restored.GetProperty("listing").GetProperty("isTakenDown").GetBoolean());
        await _factory.InScopeAsync(async services =>
            Assert.True((await services.GetRequiredService<AppDbContext>().ShortStayListings.SingleAsync(l => l.Id == stayId)).IsPublished));
    }

    [Fact(DisplayName = "Taking a property down from a property report still goes through the property take-down, not the short-stay one")]
    public async Task Admin_PropertyTakeDown_Unchanged()
    {
        var owner = await _factory.SeedUserAsync("owner");
        var reporter = await _factory.SeedUserAsync("reporter");
        var admin = await _factory.SeedUserAsync("admin", Admin);
        var propertyId = await _factory.SeedPropertyAsync(owner.Id);
        var report = await Json(await ReportProperty(_factory.AuthedClient(reporter.AccessToken), propertyId), HttpStatusCode.Created);

        await Json(await AdminPost(admin, report.GetProperty("id").GetGuid(), "take-down-listing", new { reason = "Scam." }), HttpStatusCode.OK);

        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            Assert.True((await db.Properties.IgnoreQueryFilters().SingleAsync(p => p.Id == propertyId)).IsTakenDown);
            Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == HudhudNestApi.Domain.Audit.Constants.AuditActions.ListingTakenDownByAdmin));
            Assert.Equal(0, await db.AuditLogs.CountAsync(a => a.Action == HudhudNestApi.Domain.Audit.Constants.AuditActions.ShortStayListingTakenDownByAdmin));
        });
    }

    [Fact(DisplayName = "The database requires a report to name exactly one listing")]
    public async Task Database_RequiresExactlyOneListing()
    {
        var (_, reporter, _, stayId) = await SeedAsync();
        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            // Both columns filled, and neither: both refused by CK_ListingReports_OneListing.
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $@"INSERT INTO ""ListingReports"" (""Id"", ""PropertyId"", ""ShortStayListingId"", ""ReporterUserId"", ""ListingOwnerId"", ""ListingTitleSnapshot"", ""Reason"", ""Status"", ""Priority"", ""ReopenCount"", ""IsDeleted"", ""CreatedAt"", ""UpdatedAt"")
                   VALUES ({Guid.NewGuid()}, {Guid.NewGuid()}, {stayId}, {reporter.Id}, {Guid.NewGuid()}, 't', 'Fraud', 'New', 2, 0, false, now(), now())"));
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlInterpolatedAsync(
                $@"INSERT INTO ""ListingReports"" (""Id"", ""ReporterUserId"", ""ListingOwnerId"", ""ListingTitleSnapshot"", ""Reason"", ""Status"", ""Priority"", ""ReopenCount"", ""IsDeleted"", ""CreatedAt"", ""UpdatedAt"")
                   VALUES ({Guid.NewGuid()}, {reporter.Id}, {Guid.NewGuid()}, 't', 'Fraud', 'New', 2, 0, false, now(), now())"));
        });
    }
}
