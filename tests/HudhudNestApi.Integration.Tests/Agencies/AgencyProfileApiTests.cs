using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Agencies;

/// <summary>
/// Offices directory P4 over real HTTP and PostgreSQL: the office's website and social links (normalised,
/// only https on each network's own domain, WhatsApp as an international number), weekly hours, and the
/// cover image. All owner-only, all visible on the public page.
/// </summary>
public sealed class AgencyProfileApiTests : IAsyncLifetime
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52];

    private readonly InvestmentApiTestFactory _factory = new();
    private readonly string _token = Guid.NewGuid().ToString("N")[..8];

    private SeededUser _owner = null!;
    private SeededUser _member = null!;
    private SeededUser _stranger = null!;
    private Guid _office;

    public async Task InitializeAsync()
    {
        await _factory.PrepareDatabaseAsync();
        _owner = await _factory.SeedUserAsync("pr-owner");
        _member = await _factory.SeedUserAsync("pr-member");
        _stranger = await _factory.SeedUserAsync("pr-stranger");

        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var office = Agency.Create($"Office {_token}", $"profile-{_token}", _owner.Id, "SY", DateTime.UtcNow);
            db.Agencies.Add(office);
            await db.SaveChangesAsync();
            _office = office.Id;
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

    private Task<HttpResponseMessage> PutLinks(object body, string? token = null)
        => _factory.AuthedClient(token ?? _owner.AccessToken).PutAsJsonAsync($"/api/agencies/{_office}/links", body);

    private Task<HttpResponseMessage> PutHours(object body, string? token = null)
        => _factory.AuthedClient(token ?? _owner.AccessToken).PutAsJsonAsync($"/api/agencies/{_office}/hours", body);

    private async Task<JsonElement> PublicPageAsync()
        => await Json(await _factory.CreateClient().GetAsync($"/api/agencies/profile-{_token}"));

    private static object Week(params (string Day, string[][] Ranges)[] overrides)
    {
        string[] days = ["Saturday", "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday"];
        return new
        {
            days = days.Select(d =>
            {
                var o = overrides.FirstOrDefault(x => x.Day == d);
                var ranges = o.Day is null ? [["09:00", "17:00"]] : o.Ranges;
                return new { day = d, ranges = ranges.Select(r => new { opens = r[0], closes = r[1] }).ToArray() };
            }).ToArray()
        };
    }

    [Fact]
    public async Task ContactLinks_AreNormalised_AndShownOnThePublicPage()
    {
        await Json(await PutLinks(new
        {
            website = "office.example.sy",
            links = new object[]
            {
                new { network = "Facebook", value = "https://www.facebook.com/office.sy" },
                new { network = "Instagram", value = "@office_sy" },
                new { network = "WhatsApp", value = "00963 944-123 456" },
                new { network = "Telegram", value = "" }
            }
        }));

        var page = await PublicPageAsync();
        Assert.Equal("https://office.example.sy/", page.GetProperty("website").GetString());
        var links = page.GetProperty("socialLinks").EnumerateArray()
            .ToDictionary(l => l.GetProperty("network").GetString()!, l => l.GetProperty("value").GetString());
        Assert.Equal(3, links.Count);
        Assert.Equal("https://www.facebook.com/office.sy", links["Facebook"]);
        Assert.Equal("https://instagram.com/office_sy", links["Instagram"]);
        Assert.Equal("+963944123456", links["WhatsApp"]);

        // An empty save removes everything.
        await Json(await PutLinks(new { website = (string?)null, links = Array.Empty<object>() }));
        page = await PublicPageAsync();
        Assert.Equal(JsonValueKind.Null, page.GetProperty("website").ValueKind);
        Assert.Equal(0, page.GetProperty("socialLinks").GetArrayLength());
    }

    [Theory]
    [InlineData("javascript:alert(1)", null, null)]
    [InlineData("http://office.example.sy", null, null)]
    [InlineData("https://user:pw@office.example.sy", null, null)]
    [InlineData(null, "Facebook", "https://evil.example/facebook.com/x")]
    [InlineData(null, "Facebook", "https://facebook.com.evil.example/x")]
    [InlineData(null, "Facebook", "https://facebook.com/")]
    [InlineData(null, "Instagram", "javascript:alert(1)")]
    [InlineData(null, "WhatsApp", "0944123456")]
    [InlineData(null, "WhatsApp", "https://wa.me/963944123456")]
    public async Task UnsafeOrWrongLinks_AreRefusedWith422_AndNothingIsSaved(string? website, string? network, string? value)
    {
        await Json(await PutLinks(new { website = "office.example.sy", links = Array.Empty<object>() }));

        var links = network is null ? Array.Empty<object>() : [new { network, value }];
        await Json(await PutLinks(new { website = website ?? "office.example.sy", links }), (HttpStatusCode)422);

        Assert.Equal("https://office.example.sy/", (await PublicPageAsync()).GetProperty("website").GetString());
    }

    [Fact]
    public async Task OnlyTheOwner_CanChangeTheProfile()
    {
        var body = new { website = "office.example.sy", links = Array.Empty<object>() };
        Assert.Equal(HttpStatusCode.Forbidden, (await PutLinks(body, _member.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutLinks(body, _stranger.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutHours(Week(), _member.AccessToken)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await _factory.CreateClient().PutAsJsonAsync($"/api/agencies/{_office}/links", body)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await _factory.AuthedClient(_owner.AccessToken).PutAsJsonAsync($"/api/agencies/{Guid.NewGuid()}/links", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _factory.AuthedClient(_stranger.AccessToken).DeleteAsync($"/api/agencies/{_office}/cover")).StatusCode);
    }

    [Fact]
    public async Task WorkingHours_AreStoredInWeekOrder_AndBadWeeksAreRefused()
    {
        await Json(await PutHours(Week(("Friday", []), ("Thursday", [["09:00", "14:00"], ["17:00", "24:00"]]))));

        var hours = (await PublicPageAsync()).GetProperty("workingHours").EnumerateArray().ToList();
        Assert.Equal(7, hours.Count);
        Assert.Equal("Saturday", hours[0].GetProperty("day").GetString());
        Assert.Equal("Friday", hours[6].GetProperty("day").GetString());
        Assert.Equal(0, hours[6].GetProperty("ranges").GetArrayLength());
        var thursday = hours[5].GetProperty("ranges").EnumerateArray().ToList();
        Assert.Equal(2, thursday.Count);
        Assert.Equal("24:00", thursday[1].GetProperty("closes").GetString());

        await Json(await PutHours(Week(("Monday", [["17:00", "09:00"]]))), (HttpStatusCode)422);
        await Json(await PutHours(Week(("Monday", [["09:00", "14:00"], ["13:00", "18:00"]]))), (HttpStatusCode)422);
        await Json(await PutHours(Week(("Monday", [["9:00", "14:00"]]))), (HttpStatusCode)422);
        await Json(await PutHours(Week(("Monday", [["08:00", "10:00"], ["11:00", "12:00"], ["13:00", "14:00"]]))), (HttpStatusCode)422);
        await Json(await PutHours(new { days = new[] { new { day = "Monday", ranges = Array.Empty<object>() } } }), (HttpStatusCode)422);

        await Json(await PutHours(new { days = (object?)null }));
        Assert.Equal(JsonValueKind.Null, (await PublicPageAsync()).GetProperty("workingHours").ValueKind);
    }

    [Fact]
    public async Task Cover_IsUploadedToItsOwnFolder_LeavesTheLogo_AndCanBeRemoved()
    {
        HttpContent Image(byte[] bytes, string name, string type)
        {
            var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new MediaTypeHeaderValue(type);
            form.Add(file, "file", name);
            return form;
        }

        var owner = _factory.AuthedClient(_owner.AccessToken);
        var dto = await Json(await owner.PostAsync($"/api/agencies/{_office}/cover", Image(Png, "cover.png", "image/png")));
        Assert.Contains("/cover/", dto.GetProperty("coverImageUrl").GetString());
        Assert.Equal(JsonValueKind.Null, dto.GetProperty("logoUrl").ValueKind);
        Assert.Contains("/cover/", (await PublicPageAsync()).GetProperty("coverImageUrl").GetString());

        // WebP is accepted like listing photos (the app offered it for the logo before the API took it).
        byte[] webp = [0x52, 0x49, 0x46, 0x46, 0x10, 0, 0, 0, 0x57, 0x45, 0x42, 0x50];
        dto = await Json(await owner.PostAsync($"/api/agencies/{_office}/cover", Image(webp, "cover.webp", "image/webp")));
        Assert.Contains("/cover/", dto.GetProperty("coverImageUrl").GetString());

        // Not an image (bad signature), and a stranger: refused, cover unchanged.
        await Json(await owner.PostAsync($"/api/agencies/{_office}/cover", Image([1, 2, 3, 4, 5, 6, 7, 8], "x.png", "image/png")),
            HttpStatusCode.BadRequest);
        Assert.Equal(HttpStatusCode.Forbidden, (await _factory.AuthedClient(_stranger.AccessToken)
            .PostAsync($"/api/agencies/{_office}/cover", Image(Png, "cover.png", "image/png"))).StatusCode);

        dto = await Json(await owner.DeleteAsync($"/api/agencies/{_office}/cover"));
        Assert.Equal(JsonValueKind.Null, dto.GetProperty("coverImageUrl").ValueKind);
        await _factory.InScopeAsync(async s =>
        {
            var agency = await s.GetRequiredService<AppDbContext>().Agencies.AsNoTracking().SingleAsync(a => a.Id == _office);
            Assert.Null(agency.CoverImageUrl);
            Assert.Null(agency.CoverImagePublicId);
        });
    }

    [Fact]
    public async Task SocialLinkClicks_CountAsContactClicks_InTheStats()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/agencies/{_office}/events")
        {
            Content = JsonContent.Create(new { type = "ContactClick", channel = "Instagram" })
        };
        request.Headers.Add("X-Visitor-Id", "visitor-0001-bbbbbbbbbbbb");
        request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (X11; Linux x86_64) Chrome/120 Safari/537.36");
        var result = await Json(await _factory.CreateClient().SendAsync(request));
        Assert.True(result.GetProperty("counted").GetBoolean());

        var stats = await Json(await _factory.AuthedClient(_owner.AccessToken).GetAsync($"/api/agencies/{_office}/stats?days=7"));
        Assert.Equal(1, stats.GetProperty("totals").GetProperty("contactClicks").GetInt32());
        Assert.Equal("Instagram", stats.GetProperty("contacts")[0].GetProperty("channel").GetString());
    }
}
