using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Persistence.Seeds;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Agencies;

/// <summary>
/// The Founding Office badge over real HTTP and real PostgreSQL: grant and withdrawal rules, idempotency and a
/// concurrent double grant, statistics (current and historical), the governorate distribution (zero rows,
/// an office that moved, an office with no governorate), the advisory targets, the append-only history, the
/// public flag, the notification and the admin-only authorization.
/// </summary>
public sealed class FoundingOfficeApiTests : IAsyncLifetime
{
    private readonly InvestmentApiTestFactory _factory = new();
    private readonly string _token = Guid.NewGuid().ToString("N")[..8];

    private SeededUser _admin = null!;
    private SeededUser _user = null!;
    private readonly Dictionary<string, Guid> _offices = new();
    private readonly Dictionary<string, SeededUser> _owners = new();
    private int _govA;
    private int _govB;
    private int _districtA;

    private HttpClient Admin => _factory.AuthedClient(_admin.AccessToken);
    private HttpClient Anonymous => _factory.CreateClient();

    public async Task InitializeAsync()
    {
        await _factory.PrepareDatabaseAsync();
        await _factory.InScopeAsync(services => DatabaseSeeder.SeedAsync(services));
        await _factory.InScopeAsync(services => services.GetRequiredService<ICommonLookupService>().RefreshAllAsync());

        _admin = await _factory.SeedUserAsync("fo-admin", RoleNames.Admin);
        _user = await _factory.SeedUserAsync("fo-user");

        foreach (var name in new[] { "a1", "a2", "a3", "b1", "none", "unverified", "inactive" })
            _owners[name] = await _factory.SeedUserAsync($"fo-{name}");

        // The first plan gives the office a place in the public directory (owner plan current).
        var activate = await Admin.PostAsJsonAsync(
            $"/api/admin/users/{_owners["a1"].Id}/subscription/activate", new { tier = "basic", durationDays = 30 });
        Assert.Equal(HttpStatusCode.OK, activate.StatusCode);

        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            var districts = await db.Districts.AsNoTracking().OrderBy(d => d.Id).ToListAsync();
            _govA = districts.First().GovernorateId;
            _districtA = districts.First().Id;
            _govB = districts.First(d => d.GovernorateId != _govA).GovernorateId;

            void Office(string key, int? gov, int? district, bool inactive = false)
            {
                var agency = Agency.Create($"{key} {_token}", $"{key}-{_token}", _owners[key].Id, "SY", now);
                agency.GovernorateId = gov;
                agency.DistrictId = district;
                if (inactive) agency.Deactivate(now);
                db.Agencies.Add(agency);
                _offices[key] = agency.Id;
            }

            Office("a1", _govA, _districtA);
            Office("a2", _govA, null);
            Office("a3", _govA, null);
            Office("b1", _govB, null);
            Office("none", null, null);
            Office("unverified", _govA, null);
            Office("inactive", _govA, null, inactive: true);
            await db.SaveChangesAsync();
        });

        foreach (var key in new[] { "a1", "a2", "a3", "b1", "none", "inactive" })
            await Verify(key);
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private async Task Verify(string key)
    {
        var response = await Admin.PutAsJsonAsync(
            $"/api/admin/agencies/{_offices[key]}/verification", new { status = "Verified", reason = "سجل تجاري" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return string.IsNullOrEmpty(text) ? default : JsonDocument.Parse(text).RootElement;
    }

    private Task<JsonElement> Grant(string key, HttpStatusCode expected = HttpStatusCode.OK)
        => Task.Run(async () => await Json(await Admin.PostAsync($"/api/admin/founding-offices/agencies/{_offices[key]}/grant", null), expected));

    private async Task<JsonElement> Revoke(string key, string? reason, HttpStatusCode expected = HttpStatusCode.OK)
        => await Json(await Admin.PostAsJsonAsync($"/api/admin/founding-offices/agencies/{_offices[key]}/revoke", new { reason }), expected);

    private async Task<JsonElement> Stats() => await Json(await Admin.GetAsync("/api/admin/founding-offices/statistics"));

    private async Task<JsonElement> Province(int? id)
    {
        var rows = await Json(await Admin.GetAsync("/api/admin/founding-offices/provinces"));
        return rows.EnumerateArray().Single(r =>
        {
            var g = r.GetProperty("governorateId");
            return id is null ? g.ValueKind == JsonValueKind.Null : g.ValueKind != JsonValueKind.Null && g.GetInt32() == id;
        });
    }

    private async Task<int> EventCount(string key)
        => await _factory.InScopeAsync(services => services.GetRequiredService<AppDbContext>()
            .FoundingOfficeEvents.CountAsync(e => e.AgencyId == _offices[key]));

    [Fact]
    public async Task Grant_VerifiedOffice_Succeeds_AndRecordsHistoryWithTheGovernorateAtThatTime()
    {
        var result = await Grant("a1");

        Assert.Equal("Active", result.GetProperty("badgeStatus").GetString());
        Assert.False(result.GetProperty("alreadyApplied").GetBoolean());
        Assert.Equal(_govA, result.GetProperty("governorateId").GetInt32());

        var history = await Json(await Admin.GetAsync($"/api/admin/founding-offices/agencies/{_offices["a1"]}/history"));
        var row = Assert.Single(history.GetProperty("items").EnumerateArray());
        Assert.Equal("Granted", row.GetProperty("type").GetString());
        Assert.Equal(_govA, row.GetProperty("governorateIdAtTime").GetInt32());
        Assert.Equal(_admin.Id, row.GetProperty("actorUserId").GetGuid());
    }

    [Fact]
    public async Task Grant_RefusesAnOfficeThatIsNotVerifiedOrNotActive_AndWritesNothing()
    {
        var unverified = await Grant("unverified", HttpStatusCode.Conflict);
        Assert.Equal("AGENCY_NOT_VERIFIED", unverified.GetProperty("code").GetString());

        // Inactive but verified: refused for being inactive.
        var inactive = await Grant("inactive", HttpStatusCode.Conflict);
        Assert.Equal("AGENCY_NOT_ACTIVE", inactive.GetProperty("code").GetString());

        Assert.Equal(0, await EventCount("unverified"));
        Assert.Equal(0, (await Stats()).GetProperty("historicalCount").GetInt32());
    }

    [Fact]
    public async Task Grant_Twice_IsIdempotent_NoDuplicateRowOrHistory()
    {
        await Grant("a1");
        var second = await Grant("a1");

        Assert.True(second.GetProperty("alreadyApplied").GetBoolean());
        Assert.Equal(1, await EventCount("a1"));
        var stats = await Stats();
        Assert.Equal(1, stats.GetProperty("currentCount").GetInt32());
        Assert.Equal(1, stats.GetProperty("historicalCount").GetInt32());
    }

    [Fact]
    public async Task Grant_ManyAtOnce_WritesExactlyOneBadgeAndOneHistoryRow()
    {
        var calls = Enumerable.Range(0, 8).Select(_ => Admin.PostAsync($"/api/admin/founding-offices/agencies/{_offices["a2"]}/grant", null));
        var responses = await Task.WhenAll(calls);

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        Assert.Equal(1, await EventCount("a2"));
        var badges = await _factory.InScopeAsync(services => services.GetRequiredService<AppDbContext>()
            .FoundingOfficeBadges.CountAsync(b => b.AgencyId == _offices["a2"]));
        Assert.Equal(1, badges);
    }

    [Fact]
    public async Task Revoke_NeedsAReason_AndKeepsTheOfficeAndItsHistory()
    {
        await Grant("a1");

        await Revoke("a1", null, HttpStatusCode.UnprocessableEntity);
        await Revoke("a1", "   ", HttpStatusCode.UnprocessableEntity);
        Assert.Equal(1, await EventCount("a1"));

        var revoked = await Revoke("a1", "تغيّرت سياسة الإدارة");
        Assert.Equal("Revoked", revoked.GetProperty("badgeStatus").GetString());

        // The office is untouched.
        var office = await Json(await Anonymous.GetAsync($"/api/agencies/a1-{_token}"));
        Assert.False(office.GetProperty("isFoundingOffice").GetBoolean());

        var stats = await Stats();
        Assert.Equal(0, stats.GetProperty("currentCount").GetInt32());
        Assert.Equal(1, stats.GetProperty("historicalCount").GetInt32());
        Assert.Equal(1, stats.GetProperty("revocationCount").GetInt32());

        var history = await Json(await Admin.GetAsync($"/api/admin/founding-offices/agencies/{_offices["a1"]}/history"));
        Assert.Equal(2, history.GetProperty("totalCount").GetInt32());
        Assert.Equal("Revoked", history.GetProperty("items")[0].GetProperty("type").GetString());
        Assert.Equal("تغيّرت سياسة الإدارة", history.GetProperty("items")[0].GetProperty("reason").GetString());

        // Withdrawing again is a no-op.
        var again = await Revoke("a1", "مرة ثانية");
        Assert.True(again.GetProperty("alreadyApplied").GetBoolean());
        Assert.Equal(2, await EventCount("a1"));
    }

    [Fact]
    public async Task Revoke_AnOfficeThatNeverHeldTheBadge_Is404()
        => await Revoke("a3", "سبب", HttpStatusCode.NotFound);

    [Fact]
    public async Task Regrant_AfterWithdrawal_IsAllowed_CountsTheOfficeOnceHistorically()
    {
        await Grant("a1");
        await Revoke("a1", "سبب");
        var again = await Grant("a1");

        Assert.False(again.GetProperty("alreadyApplied").GetBoolean());
        var stats = await Stats();
        Assert.Equal(1, stats.GetProperty("currentCount").GetInt32());
        Assert.Equal(1, stats.GetProperty("historicalCount").GetInt32()); // one office, granted twice
        Assert.Equal(1, stats.GetProperty("revocationCount").GetInt32());

        var list = await Json(await Admin.GetAsync("/api/admin/founding-offices"));
        var item = Assert.Single(list.GetProperty("items").EnumerateArray());
        Assert.Equal(2, item.GetProperty("grantCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, item.GetProperty("revokedAt").ValueKind); // the old withdrawal is history only
    }

    [Fact]
    public async Task Statistics_AndProvinceTable_AreComputedByTheServer_IncludingZeroProvinces()
    {
        await Grant("a1");
        await Grant("a2");
        await Grant("b1");
        await Grant("none");
        await Revoke("a2", "سبب");

        var stats = await Stats();
        Assert.Equal(3, stats.GetProperty("currentCount").GetInt32());   // a1, b1, none
        Assert.Equal(4, stats.GetProperty("historicalCount").GetInt32());
        Assert.Equal(1, stats.GetProperty("revocationCount").GetInt32());
        Assert.Equal(2, stats.GetProperty("provincesWithOffices").GetInt32());
        Assert.Equal(4, stats.GetProperty("grantedLast30Days").GetInt32());
        Assert.Equal(1, stats.GetProperty("unclassifiedCurrentCount").GetInt32());

        var provinces = await Json(await Admin.GetAsync("/api/admin/founding-offices/provinces"));
        var activeGovernorates = await _factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().Governorates.CountAsync(g => g.IsActive));
        // Every approved governorate appears (zeros included) plus the one unclassified row.
        Assert.Equal(activeGovernorates + 1, provinces.GetArrayLength());

        var a = await Province(_govA);
        Assert.Equal(1, a.GetProperty("currentCount").GetInt32());
        Assert.Equal(2, a.GetProperty("grantedHistoricalCount").GetInt32());
        Assert.Equal(1, a.GetProperty("revokedCount").GetInt32());
        Assert.Equal(33.3, a.GetProperty("percentOfTotal").GetDouble());

        var unclassified = await Province(null);
        Assert.Equal(1, unclassified.GetProperty("currentCount").GetInt32());

        var zero = provinces.EnumerateArray().First(r => r.GetProperty("governorateId").ValueKind != JsonValueKind.Null
                                                          && r.GetProperty("governorateId").GetInt32() != _govA
                                                          && r.GetProperty("governorateId").GetInt32() != _govB);
        Assert.Equal(0, zero.GetProperty("currentCount").GetInt32());
        Assert.Equal(0.0, zero.GetProperty("percentOfTotal").GetDouble());
    }

    [Fact]
    public async Task OfficeWithoutAGovernorate_IsGrantedAsUnclassified_NeverGuessed()
    {
        var result = await Grant("none");
        Assert.Equal(JsonValueKind.Null, result.GetProperty("governorateId").ValueKind);

        var history = await Json(await Admin.GetAsync($"/api/admin/founding-offices/agencies/{_offices["none"]}/history"));
        Assert.Equal(JsonValueKind.Null, history.GetProperty("items")[0].GetProperty("governorateIdAtTime").ValueKind);

        var unclassified = await Json(await Admin.GetAsync("/api/admin/founding-offices?unclassified=true"));
        Assert.Equal(1, unclassified.GetProperty("totalCount").GetInt32());
        var eligibility = await Json(await Admin.GetAsync($"/api/admin/founding-offices/agencies/{_offices["none"]}/eligibility"));
        Assert.False(eligibility.GetProperty("provinceKnown").GetBoolean());
    }

    [Fact]
    public async Task ChangingTheOfficeGovernorate_MovesCurrentStats_ButKeepsTheHistoricalOne_AndTheBadge()
    {
        await Grant("a1");
        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            await db.Agencies.Where(a => a.Id == _offices["a1"])
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.GovernorateId, _govB).SetProperty(a => a.DistrictId, (int?)null));
        });

        Assert.Equal(0, (await Province(_govA)).GetProperty("currentCount").GetInt32());
        Assert.Equal(1, (await Province(_govB)).GetProperty("currentCount").GetInt32());
        Assert.Equal(1, (await Province(_govA)).GetProperty("grantedHistoricalCount").GetInt32());
        Assert.Equal(0, (await Province(_govB)).GetProperty("grantedHistoricalCount").GetInt32());

        var item = Assert.Single((await Json(await Admin.GetAsync("/api/admin/founding-offices"))).GetProperty("items").EnumerateArray());
        Assert.Equal("Active", item.GetProperty("badgeStatus").GetString());   // the badge stayed
        Assert.Equal(_govB, item.GetProperty("governorateId").GetInt32());     // current
        Assert.Equal(_govA, item.GetProperty("grantedGovernorateId").GetInt32()); // at grant

        // Nothing was granted to anyone else.
        Assert.Equal(1, (await Stats()).GetProperty("currentCount").GetInt32());
    }

    [Fact]
    public async Task Targets_AreAdvisory_GrantingPastThemIsAllowed_WithANotice()
    {
        var set = await Json(await Admin.PutAsJsonAsync($"/api/admin/founding-offices/provinces/{_govA}/target", new { targetCount = 1 }));
        Assert.Equal("Below", set.GetProperty("targetState").GetString());
        Assert.Equal(1, set.GetProperty("remaining").GetInt32());

        var first = await Grant("a1");
        Assert.False(first.GetProperty("exceedsRegionalTarget").GetBoolean());

        var preview = await Json(await Admin.GetAsync($"/api/admin/founding-offices/agencies/{_offices["a2"]}/eligibility"));
        Assert.True(preview.GetProperty("wouldExceedTarget").GetBoolean());

        var second = await Grant("a2"); // the second office in a governorate with target 1: allowed
        Assert.True(second.GetProperty("exceedsRegionalTarget").GetBoolean());
        Assert.Equal("Exceeded", (await Province(_govA)).GetProperty("targetState").GetString());

        // A governorate without any target grants freely.
        var free = await Grant("b1");
        Assert.False(free.GetProperty("exceedsRegionalTarget").GetBoolean());

        var cancelled = await Json(await Admin.DeleteAsync($"/api/admin/founding-offices/provinces/{_govA}/target"));
        Assert.Equal("NoTarget", cancelled.GetProperty("targetState").GetString());
        Assert.Equal(JsonValueKind.Null, cancelled.GetProperty("targetCount").ValueKind);

        await Json(await Admin.PutAsJsonAsync($"/api/admin/founding-offices/provinces/{_govA}/target", new { targetCount = 0 }),
            HttpStatusCode.UnprocessableEntity);
        await Json(await Admin.PutAsJsonAsync("/api/admin/founding-offices/provinces/99999/target", new { targetCount = 3 }),
            HttpStatusCode.NotFound);

        var targets = await Json(await Admin.GetAsync("/api/admin/founding-offices/targets?onlyWithTarget=true"));
        Assert.Equal(0, targets.GetArrayLength());
    }

    [Fact]
    public async Task ProvinceDetail_ListsDistrictsAndTheNoDistrictBucket()
    {
        await Grant("a1");
        await Grant("a2");

        var detail = await Json(await Admin.GetAsync($"/api/admin/founding-offices/provinces/{_govA}"));
        Assert.Equal(2, detail.GetProperty("province").GetProperty("currentCount").GetInt32());
        var districts = detail.GetProperty("districts").EnumerateArray().ToList();
        Assert.Equal(1, districts.Single(d => d.GetProperty("districtId").ValueKind != JsonValueKind.Null
                                               && d.GetProperty("districtId").GetInt32() == _districtA).GetProperty("currentCount").GetInt32());
        Assert.Equal(1, districts.Single(d => d.GetProperty("districtId").ValueKind == JsonValueKind.Null).GetProperty("currentCount").GetInt32());

        await Json(await Admin.GetAsync("/api/admin/founding-offices/provinces/99999"), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task List_FiltersSortsAndPages_OnTheServer()
    {
        foreach (var key in new[] { "a1", "a2", "a3", "b1" }) await Grant(key);
        await Revoke("a3", "سبب");

        var all = await Json(await Admin.GetAsync("/api/admin/founding-offices?pageSize=2&page=2&sort=NameAsc"));
        Assert.Equal(4, all.GetProperty("totalCount").GetInt32());
        Assert.Equal(2, all.GetProperty("items").GetArrayLength());
        Assert.Equal(2, all.GetProperty("page").GetInt32());

        var inA = await Json(await Admin.GetAsync($"/api/admin/founding-offices?governorateId={_govA}"));
        Assert.Equal(3, inA.GetProperty("totalCount").GetInt32());
        var active = await Json(await Admin.GetAsync($"/api/admin/founding-offices?governorateId={_govA}&status=Active"));
        Assert.Equal(2, active.GetProperty("totalCount").GetInt32());
        var revoked = await Json(await Admin.GetAsync("/api/admin/founding-offices?status=Revoked"));
        Assert.Equal("a3", revoked.GetProperty("items")[0].GetProperty("name").GetString()!.Split(' ')[0]);
        var byDistrict = await Json(await Admin.GetAsync($"/api/admin/founding-offices?districtId={_districtA}"));
        Assert.Equal(1, byDistrict.GetProperty("totalCount").GetInt32());
        var search = await Json(await Admin.GetAsync($"/api/admin/founding-offices?search=b1%20{_token}"));
        Assert.Equal(1, search.GetProperty("totalCount").GetInt32());

        var asc = await Json(await Admin.GetAsync("/api/admin/founding-offices?sort=GrantedAtAsc"));
        Assert.StartsWith("a1", asc.GetProperty("items")[0].GetProperty("name").GetString());
        var desc = await Json(await Admin.GetAsync("/api/admin/founding-offices?sort=GrantedAtDesc"));
        Assert.StartsWith("b1", desc.GetProperty("items")[0].GetProperty("name").GetString());

        await Json(await Admin.GetAsync("/api/admin/founding-offices?pageSize=500"), HttpStatusCode.UnprocessableEntity);
        await Json(await Admin.GetAsync("/api/admin/founding-offices/provinces?sortBy=bogus"), HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Provinces_SearchAndSort()
    {
        await Grant("a1");
        await Grant("a2");
        await Grant("b1");

        var sorted = await Json(await Admin.GetAsync("/api/admin/founding-offices/provinces?sortBy=count&descending=true"));
        Assert.Equal(_govA, sorted[0].GetProperty("governorateId").GetInt32());
        Assert.Equal(_govB, sorted[1].GetProperty("governorateId").GetInt32());

        var nameEn = (await Province(_govB)).GetProperty("nameEn").GetString()!;
        var found = await Json(await Admin.GetAsync($"/api/admin/founding-offices/provinces?search={Uri.EscapeDataString(nameEn)}"));
        Assert.Contains(found.EnumerateArray(), r => r.GetProperty("governorateId").GetInt32() == _govB);
        Assert.True(found.GetArrayLength() < 14);
    }

    [Fact]
    public async Task PublicPages_ShowOnlyAPlainFlag_AndNeverTheReasonOrTheAdmin()
    {
        await Grant("a1");

        var page = await Json(await Anonymous.GetAsync($"/api/agencies/a1-{_token}"));
        Assert.True(page.GetProperty("isFoundingOffice").GetBoolean());

        var card = await Json(await Anonymous.GetAsync($"/api/agencies?search=a1%20{_token}"));
        Assert.True(Assert.Single(card.GetProperty("items").EnumerateArray()).GetProperty("isFoundingOffice").GetBoolean());

        await Revoke("a1", "ملاحظة داخلية سرية");
        var publicText = await (await Anonymous.GetAsync($"/api/agencies/a1-{_token}")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("ملاحظة داخلية سرية", publicText);
        Assert.DoesNotContain(_admin.Id.ToString(), publicText);
        Assert.False(JsonDocument.Parse(publicText).RootElement.GetProperty("isFoundingOffice").GetBoolean());

        var cardText = await (await Anonymous.GetAsync($"/api/agencies?search={_token}")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("ملاحظة داخلية سرية", cardText);
    }

    [Fact]
    public async Task ListingPage_CarriesTheFlagOfItsOffice()
    {
        // Two listings, because the public detail response is cached per listing.
        Guid founding = Guid.Empty, ordinary = Guid.Empty;
        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            HudhudNestApi.Domain.Listings.Entities.Property Listing(string key)
            {
                var p = HudhudNestApi.Domain.Listings.Entities.Property.Create("flat", "d", _owners[key].Id, HudhudNestApi.Domain.Enums.ListingType.ForSale);
                p.SetAgency(_offices[key]);
                db.Properties.Add(p);
                return p;
            }
            founding = Listing("a1").Id;
            ordinary = Listing("a2").Id;
            await db.SaveChangesAsync();
        });
        await Grant("a1");

        var yes = await Json(await Anonymous.GetAsync($"/api/properties/{founding}"));
        Assert.True(yes.GetProperty("agencyIsFoundingOffice").GetBoolean());
        var no = await Json(await Anonymous.GetAsync($"/api/properties/{ordinary}"));
        Assert.False(no.GetProperty("agencyIsFoundingOffice").GetBoolean());
    }

    [Fact]
    public async Task EditingTheOfficeOrItsLanguage_NeverGrantsOrWithdrawsTheBadge()
    {
        await Grant("a1");
        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var agency = await db.Agencies.FirstAsync(a => a.Id == _offices["a1"]);
            agency.UpdateProfile("اسم جديد", "وصف", null, null, "دمشق", DateTime.UtcNow);
            await db.SaveChangesAsync();
        });
        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            await db.Agencies.Where(a => a.Id == _offices["a2"]).ExecuteUpdateAsync(s => s.SetProperty(a => a.City, "x"));
        });

        var stats = await Stats();
        Assert.Equal(1, stats.GetProperty("currentCount").GetInt32());
        Assert.Equal(1, stats.GetProperty("historicalCount").GetInt32());
        Assert.Equal(1, await EventCount("a1"));
        Assert.Equal(0, await EventCount("a2"));

        // The history row keeps the name the office had.
        var history = await Json(await Admin.GetAsync($"/api/admin/founding-offices/agencies/{_offices["a1"]}/history"));
        var row = history.GetProperty("items")[0];
        Assert.Equal("اسم جديد", row.GetProperty("officeName").GetString());
        Assert.StartsWith("a1", row.GetProperty("officeNameAtTime").GetString());
    }

    [Fact]
    public async Task OnlyAdministrators_CanUseTheAdminEndpoints()
    {
        string[] gets =
        [
            "/api/admin/founding-offices", "/api/admin/founding-offices/statistics", "/api/admin/founding-offices/provinces",
            "/api/admin/founding-offices/history", "/api/admin/founding-offices/targets",
        ];
        var user = _factory.AuthedClient(_user.AccessToken);
        foreach (var url in gets)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.GetAsync(url)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync(url)).StatusCode);
        }

        var grant = $"/api/admin/founding-offices/agencies/{_offices["a1"]}/grant";
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.PostAsync(grant, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsync(grant, null)).StatusCode);

        // The owner of the office cannot grant it to themselves.
        var owner = _factory.AuthedClient(_owners["a1"].AccessToken);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsync(grant, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsJsonAsync(
            $"/api/admin/founding-offices/agencies/{_offices["a1"]}/revoke", new { reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PutAsJsonAsync(
            $"/api/admin/founding-offices/provinces/{_govA}/target", new { targetCount = 5 })).StatusCode);

        Assert.Equal(0, (await Stats()).GetProperty("historicalCount").GetInt32());
    }

    [Fact]
    public async Task History_IsAppendOnly_EvenForDirectSql()
    {
        await Grant("a1");

        var connectionString = Environment.GetEnvironmentVariable("TEST_POSTGRES_CONNECTION_STRING")
                               ?? Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")!;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();

        foreach (var sql in new[]
                 {
                     "UPDATE \"FoundingOfficeEvents\" SET \"Reason\" = 'rewritten'",
                     "DELETE FROM \"FoundingOfficeEvents\"",
                 })
        {
            await using var command = new NpgsqlCommand(sql, connection);
            var ex = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
            Assert.Equal(PostgresErrorCodes.RestrictViolation, ex.SqlState);
        }

        Assert.Equal(1, await EventCount("a1"));
    }

    [Fact]
    public async Task Grant_NotifiesTheOwner_Withdrawal_DoesNotCarryTheReason()
    {
        await Grant("a1");
        await Revoke("a1", "ملاحظة داخلية سرية");

        var texts = await _factory.InScopeAsync(services => services.GetRequiredService<AppDbContext>()
            .Notifications.Where(n => n.RecipientId == _owners["a1"].Id).OrderBy(n => n.CreatedAt).Select(n => n.Message).ToListAsync());

        Assert.Equal(2, texts.Count);
        Assert.DoesNotContain(texts, t => t.Contains("ملاحظة داخلية سرية"));
    }

    [Fact]
    public async Task History_FiltersByTypeAndGovernorate_AndPages()
    {
        await Grant("a1");
        await Grant("b1");
        await Revoke("a1", "سبب");

        var all = await Json(await Admin.GetAsync("/api/admin/founding-offices/history"));
        Assert.Equal(3, all.GetProperty("totalCount").GetInt32());
        Assert.Equal("Revoked", all.GetProperty("items")[0].GetProperty("type").GetString());

        var revoked = await Json(await Admin.GetAsync("/api/admin/founding-offices/history?type=Revoked"));
        Assert.Equal(1, revoked.GetProperty("totalCount").GetInt32());
        var inB = await Json(await Admin.GetAsync($"/api/admin/founding-offices/history?governorateId={_govB}"));
        Assert.Equal(1, inB.GetProperty("totalCount").GetInt32());
        var paged = await Json(await Admin.GetAsync("/api/admin/founding-offices/history?pageSize=1&page=3"));
        Assert.Equal(1, paged.GetProperty("items").GetArrayLength());
    }
}
