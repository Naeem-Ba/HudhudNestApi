using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using HudhudNestApi.Application.Agencies.Analytics;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Listings;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Agencies;

/// <summary>
/// Office QR code and statistics over real HTTP and PostgreSQL: the permanent code (owner only, created once,
/// never replaced), resolving a scan, the public event endpoint (deduped per visitor, own traffic and bots not
/// counted, nonsense refused), the owner statistics, and retention keeping the per-day totals.
/// </summary>
public sealed class AgencyAnalyticsApiTests : IAsyncLifetime
{
    private const string Browser = "Mozilla/5.0 (Linux; Android 14) AppleWebKit/537.36 Chrome/120 Mobile Safari/537.36";

    private readonly InvestmentApiTestFactory _factory = new();
    private readonly string _token = Guid.NewGuid().ToString("N")[..8];

    private SeededUser _owner = null!;
    private SeededUser _member = null!;
    private SeededUser _stranger = null!;
    private SeededUser _admin = null!;
    private Guid _office, _inactive;

    public async Task InitializeAsync()
    {
        await _factory.PrepareDatabaseAsync();
        _admin = await _factory.SeedUserAsync("an-admin", RoleNames.Admin);
        _owner = await _factory.SeedUserAsync("an-owner");
        _member = await _factory.SeedUserAsync("an-member");
        _stranger = await _factory.SeedUserAsync("an-stranger");
        var inactiveOwner = await _factory.SeedUserAsync("an-inactive");

        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            var office = Agency.Create($"Office {_token}", $"office-{_token}", _owner.Id, "SY", now);
            var inactive = Agency.Create($"Closed {_token}", $"closed-{_token}", inactiveOwner.Id, "SY", now);
            inactive.Deactivate(now);
            db.Agencies.AddRange(office, inactive);
            await db.SaveChangesAsync();
            (_office, _inactive) = (office.Id, inactive.Id);

            await db.UserAccounts.Where(u => u.Id == _member.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.AgencyId, (Guid?)office.Id));
        });
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return string.IsNullOrEmpty(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    private HttpRequestMessage Request(HttpMethod method, string url, string? visitor, object? body = null,
        string? userAgent = Browser, string? bearer = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (visitor is not null) request.Headers.Add("X-Visitor-Id", visitor);
        if (userAgent is not null) request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        if (bearer is not null) request.Headers.Authorization = new("Bearer", bearer);
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    private Task<HttpResponseMessage> Event(object body, string? visitor, string? userAgent = Browser, string? bearer = null, Guid? office = null)
        => _factory.CreateClient().SendAsync(
            Request(HttpMethod.Post, $"/api/agencies/{office ?? _office}/events", visitor, body, userAgent, bearer));

    private static string Visitor(int n) => $"visitor-{n:D4}-aaaaaaaaaaaa";

    private async Task<string> QrCodeAsync()
    {
        var qr = await Json(await _factory.AuthedClient(_owner.AccessToken).GetAsync($"/api/agencies/{_office}/qr"));
        return qr.GetProperty("code").GetString()!;
    }

    private async Task<JsonElement> StatsAsync(int days = 30)
        => await Json(await _factory.AuthedClient(_owner.AccessToken).GetAsync($"/api/agencies/{_office}/stats?days={days}"));

    [Fact]
    public async Task QrCode_IsOwnerOnly_CreatedOnce_AndNeverChanges()
    {
        var first = await QrCodeAsync();
        Assert.True(Agency.IsValidQrCode(first), first);
        Assert.Equal(first, await QrCodeAsync());

        Assert.Equal(HttpStatusCode.Forbidden,
            (await _factory.AuthedClient(_stranger.AccessToken).GetAsync($"/api/agencies/{_office}/qr")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _factory.AuthedClient(_member.AccessToken).GetAsync($"/api/agencies/{_office}/qr")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().GetAsync($"/api/agencies/{_office}/qr")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await _factory.AuthedClient(_owner.AccessToken).GetAsync($"/api/agencies/{Guid.NewGuid()}/qr")).StatusCode);

        // The domain refuses a second code too.
        await _factory.InScopeAsync(async s =>
        {
            var agency = await s.GetRequiredService<AppDbContext>().Agencies.SingleAsync(a => a.Id == _office);
            Assert.Throws<HudhudNestApi.Domain.Common.Exceptions.DomainException>(() => agency.AssignQrCode("23456789", DateTime.UtcNow));
        });
    }

    [Fact]
    public async Task ResolvingTheQrCode_LeadsToTheOffice_CountsTheScanOncePerVisitor()
    {
        var code = await QrCodeAsync();
        var client = _factory.CreateClient();

        var resolved = await Json(await client.SendAsync(Request(HttpMethod.Get, $"/api/agencies/qr/{code}", Visitor(1))));
        Assert.Equal($"office-{_token}", resolved.GetProperty("slug").GetString());

        // Same visitor again (cooldown), a capitalised code from another visitor, a bot: one more scan only.
        await Json(await client.SendAsync(Request(HttpMethod.Get, $"/api/agencies/qr/{code}", Visitor(1))));
        await Json(await client.SendAsync(Request(HttpMethod.Get, $"/api/agencies/qr/{code.ToUpperInvariant()}", Visitor(2))));
        await Json(await client.SendAsync(Request(HttpMethod.Get, $"/api/agencies/qr/{code}", Visitor(3), userAgent: "curl/8.0")));

        var stats = await StatsAsync();
        Assert.Equal(2, stats.GetProperty("totals").GetProperty("qrScans").GetInt32());

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/agencies/qr/zzzzzzzz")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/agencies/qr/not-a-code")).StatusCode);
    }

    [Fact]
    public async Task Events_AreCountedOncePerVisitor_WithoutOwnTrafficOrBots()
    {
        object View(string source) => new { type = "ProfileView", source };

        Assert.True((await Json(await Event(View("Qr"), Visitor(10)))).GetProperty("counted").GetBoolean());
        var again = await Json(await Event(View("Qr"), Visitor(10)));
        Assert.False(again.GetProperty("counted").GetBoolean());
        Assert.Equal("cooldown", again.GetProperty("reason").GetString());

        await Json(await Event(View("Directory"), Visitor(11)));
        await Json(await Event(new { type = "ContactClick", channel = "WhatsApp" }, Visitor(11)));
        await Json(await Event(new { type = "ContactClick", channel = "Phone" }, Visitor(11)));
        await Json(await Event(new { type = "ListingClick" }, Visitor(12)));
        await Json(await Event(new { type = "Share", channel = "CopyLink" }, Visitor(12)));

        // Not an audience: owner, member, admin, a bot.
        Assert.Equal("own-office", (await Json(await Event(View("Direct"), null, bearer: _owner.AccessToken))).GetProperty("reason").GetString());
        Assert.Equal("own-office", (await Json(await Event(View("Direct"), null, bearer: _member.AccessToken))).GetProperty("reason").GetString());
        Assert.Equal("own-office", (await Json(await Event(View("Direct"), null, bearer: _admin.AccessToken))).GetProperty("reason").GetString());
        Assert.Equal("automated", (await Json(await Event(View("Direct"), Visitor(13), userAgent: "Googlebot/2.1"))).GetProperty("reason").GetString());

        var stats = await StatsAsync(7);
        var totals = stats.GetProperty("totals");
        Assert.Equal(2, totals.GetProperty("profileViews").GetInt32());
        Assert.Equal(2, totals.GetProperty("contactClicks").GetInt32());
        Assert.Equal(1, totals.GetProperty("listingClicks").GetInt32());
        Assert.Equal(1, totals.GetProperty("shares").GetInt32());
        Assert.Equal(3, stats.GetProperty("uniqueVisitors").GetInt32());
        Assert.Equal(7, stats.GetProperty("daily").GetArrayLength());
        Assert.Equal(2, stats.GetProperty("daily")[6].GetProperty("profileViews").GetInt32());

        var sources = stats.GetProperty("viewSources").EnumerateArray().Select(s => s.GetProperty("source").GetString()).ToHashSet();
        Assert.Equal(new HashSet<string?> { "Qr", "Directory" }, sources);
        var contacts = stats.GetProperty("contacts").EnumerateArray().Select(s => s.GetProperty("channel").GetString()).ToHashSet();
        Assert.Equal(new HashSet<string?> { "WhatsApp", "Phone" }, contacts);
    }

    [Fact]
    public async Task Events_RefuseNonsense_AndHiddenOffices()
    {
        // The client cannot claim a QR scan, nor send a channel or source where none belongs.
        await Json(await Event(new { type = "QrScan", source = "Qr" }, Visitor(20)), HttpStatusCode.UnprocessableEntity);
        await Json(await Event(new { type = "ContactClick" }, Visitor(20)), HttpStatusCode.UnprocessableEntity);
        await Json(await Event(new { type = "ProfileView" }, Visitor(20)), HttpStatusCode.UnprocessableEntity);
        await Json(await Event(new { type = "ListingClick", channel = "Phone" }, Visitor(20)), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(HttpStatusCode.BadRequest, (await Event(new { type = "Hack" }, Visitor(20))).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await Event(new { type = "ListingClick" }, Visitor(20), office: _inactive)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Event(new { type = "ListingClick" }, Visitor(20), office: Guid.NewGuid())).StatusCode);

        var stats = await StatsAsync();
        Assert.Equal(0, stats.GetProperty("totals").GetProperty("listingClicks").GetInt32());
    }

    [Fact]
    public async Task Stats_AreOwnerOnly_AndTheRangeIsBounded()
    {
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _factory.AuthedClient(_stranger.AccessToken).GetAsync($"/api/agencies/{_office}/stats")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _factory.AuthedClient(_member.AccessToken).GetAsync($"/api/agencies/{_office}/stats")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await _factory.AuthedClient(_owner.AccessToken).GetAsync($"/api/agencies/{_office}/stats?days=365")).StatusCode);

        var empty = await StatsAsync(90);
        Assert.Equal(90, empty.GetProperty("daily").GetArrayLength());
        Assert.Equal(0, empty.GetProperty("uniqueVisitors").GetInt32());
    }

    [Fact]
    public async Task Retention_PurgesTheLedger_ButKeepsTheDailyTotals()
    {
        await _factory.InScopeAsync(async s =>
        {
            var repo = s.GetRequiredService<IAgencyAnalyticsRepository>();
            Assert.True(await repo.TryRecordAsync(_office, AgencyProfileEventType.ProfileView, AgencyEventChannel.None,
                AgencyEventSource.Direct, new string('7', 64), 1, DateTime.UtcNow.AddDays(-120)));
        });

        var service = new ListingViewRetentionHostedService(
            _factory.Services.GetRequiredService<IServiceScopeFactory>(),
            _factory.Services.GetRequiredService<ILogger<ListingViewRetentionHostedService>>());
        Assert.True(await service.RunOnceAsync(CancellationToken.None) >= 1);

        await _factory.InScopeAsync(async s =>
        {
            var db = s.GetRequiredService<AppDbContext>();
            Assert.False(await db.AgencyProfileEvents.AnyAsync(e => e.AgencyId == _office));
            Assert.Equal(1, await db.AgencyProfileDailyStats.Where(d => d.AgencyId == _office).SumAsync(d => d.Count));
        });
    }
}
