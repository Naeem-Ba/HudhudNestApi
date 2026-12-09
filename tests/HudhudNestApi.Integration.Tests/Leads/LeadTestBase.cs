using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Persistence.Seeds;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Leads;

/// <summary>
/// Shared setup for the public-lead tests: a real host and PostgreSQL, a few governorates and districts from the seed
/// data, and a helper that creates a complete, listed office (owner, active plan, agency, membership).
/// </summary>
public abstract class LeadTestBase : IAsyncLifetime
{
    protected readonly InvestmentApiTestFactory Factory;
    protected readonly string Token = Guid.NewGuid().ToString("N")[..8];

    protected SeededUser AdminUser = null!;
    protected int GovA, GovB, DistrictA1, DistrictA2;
    protected int? NeighborhoodA1;

    protected LeadTestBase(IReadOnlyDictionary<string, string?>? config = null, Action<IServiceCollection>? services = null)
    {
        var settings = new Dictionary<string, string?>
        {
            // Deterministic tests: no neighbouring-governorate fallback unless a test asks for it, and generous abuse caps.
            ["Leads:MinimumCoverage"] = "0",
            ["Leads:MaxPerClientHour"] = "1000",
            ["Leads:ChallengeAfterPerClientHour"] = "1000",
            ["Leads:MaxPerPhoneDay"] = "50",
        };
        if (config is not null) foreach (var (k, v) in config) settings[k] = v;
        Factory = services is null ? new InvestmentApiTestFactory(settings) : new InvestmentApiTestFactory(settings, services);
    }

    protected HttpClient Admin => Factory.AuthedClient(AdminUser.AccessToken);
    protected HttpClient Anonymous => Factory.CreateClient();
    protected HttpClient As(SeededUser user) => Factory.AuthedClient(user.AccessToken);

    public virtual async Task InitializeAsync()
    {
        await Factory.PrepareDatabaseAsync();
        await Factory.InScopeAsync(services => DatabaseSeeder.SeedAsync(services));
        await Factory.InScopeAsync(services => services.GetRequiredService<ICommonLookupService>().RefreshAllAsync());
        AdminUser = await Factory.SeedUserAsync("lead-admin", RoleNames.Admin);

        await Factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var districts = await db.Districts.AsNoTracking().OrderBy(d => d.Id).ToListAsync();
            GovA = districts.First().GovernorateId;
            var inA = districts.Where(d => d.GovernorateId == GovA).Take(2).ToList();
            DistrictA1 = inA[0].Id;
            DistrictA2 = inA[1].Id;
            GovB = districts.First(d => d.GovernorateId != GovA).GovernorateId;
            NeighborhoodA1 = await db.Neighborhoods.AsNoTracking().Where(n => n.DistrictId == DistrictA1)
                .Select(n => (int?)n.Id).FirstOrDefaultAsync();
        });
    }

    public Task DisposeAsync()
    {
        Factory.Dispose();
        return Task.CompletedTask;
    }

    protected sealed record Office(Guid AgencyId, SeededUser Owner);

    /// <summary>A complete office: owner with an active plan, agency at the given place, owner joined to it.</summary>
    protected async Task<Office> MakeOfficeAsync(
        string key, int? gov, int? district = null, bool active = true, bool withPlan = true,
        bool acceptsBuy = true, bool acceptsRent = true, int? neighborhood = null)
    {
        var owner = await Factory.SeedUserAsync($"lead-{key}");
        if (withPlan)
        {
            var response = await Admin.PostAsJsonAsync(
                $"/api/admin/users/{owner.Id}/subscription/activate", new { tier = "basic", durationDays = 30 });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Guid agencyId = default;
        await Factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;
            var agency = Agency.Create($"{key} {Token}", $"{key}-{Token}".ToLowerInvariant(), owner.Id, "SY", now);
            agency.GovernorateId = gov;
            agency.DistrictId = district;
            agency.NeighborhoodId = neighborhood;
            agency.SetLeadPreferences(acceptsBuy, acceptsRent, now);
            if (!active) agency.Deactivate(now);
            db.Agencies.Add(agency);
            var user = await db.UserAccounts.FirstAsync(u => u.Id == owner.Id);
            user.JoinAgency(agency.Id, now);
            await db.SaveChangesAsync();
            agencyId = agency.Id;
        });
        return new Office(agencyId, owner);
    }

    /// <summary>Another member of the office (staff). Optionally banned, locked out, deleted or already left again.</summary>
    protected async Task<SeededUser> AddMemberAsync(
        Office office, string key, bool banned = false, bool lockedOut = false, bool deleted = false, bool left = false)
    {
        var member = await Factory.SeedUserAsync($"lead-{key}");
        await Factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var user = await db.UserAccounts.FirstAsync(u => u.Id == member.Id);
            user.JoinAgency(office.AgencyId, DateTime.UtcNow);
            if (left) user.LeaveAgency(DateTime.UtcNow);
            await db.SaveChangesAsync();
            if (banned) await db.Users.Where(u => u.Id == member.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.IsBanned, true));
            if (lockedOut)
                await db.Users.Where(u => u.Id == member.Id)
                    .ExecuteUpdateAsync(u => u.SetProperty(x => x.LockoutEnd, DateTimeOffset.UtcNow.AddDays(1)));
            if (deleted) await db.UserAccounts.Where(u => u.Id == member.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.IsDeleted, true));
        });
        return member;
    }

    protected async Task<Guid> MakePropertyAsync(Guid ownerId, Guid? agencyId, ListingType type, int gov, int? district = null)
        => await Factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var property = Property.Create($"Lead property {Guid.NewGuid():N}", "desc", ownerId, type);
            if (agencyId is { } id) property.SetAgency(id);
            property.GovernorateId = gov;
            property.DistrictId = district;
            db.Properties.Add(property);
            await db.SaveChangesAsync();
            return property.Id;
        });

    protected static object Lead(
        string key, string phone, string kind = "Buy", int? gov = null, int? district = null, Guid? propertyId = null,
        bool consent = true, object? extra = null)
    {
        var dict = new Dictionary<string, object?>
        {
            ["idempotencyKey"] = key,
            ["kind"] = kind,
            ["fullName"] = "Test Visitor",
            ["phoneCountryCode"] = "+963",
            ["phone"] = phone,
            ["preferredContact"] = "WhatsApp",
            ["governorateId"] = gov,
            ["districtId"] = district,
            ["propertyId"] = propertyId,
            ["details"] = "Looking for two bedrooms",
            ["privacyConsent"] = consent,
            ["language"] = "ar",
        };
        if (extra is not null)
            foreach (var p in extra.GetType().GetProperties()) dict[char.ToLowerInvariant(p.Name[0]) + p.Name[1..]] = p.GetValue(extra);
        return dict;
    }

    protected static string NewKey() => Guid.NewGuid().ToString("N");

    protected static string NewPhone() => "9" + Random.Shared.NextInt64(10_000_000, 99_999_999);

    protected async Task<string> SubmitAsync(object body, HttpStatusCode expected = HttpStatusCode.Created)
    {
        var response = await Anonymous.PostAsJsonAsync("/api/public-leads", body);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.TryGetProperty("referenceCode", out var r) ? r.GetString()! : text;
    }

    protected static async Task<JsonElement> Json(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return string.IsNullOrEmpty(text) ? default : JsonDocument.Parse(text).RootElement;
    }

    protected Task<Guid> LeadIdAsync(string reference)
        => Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PublicLeads.AsNoTracking()
            .Where(l => l.ReferenceCode == reference).Select(l => l.Id).SingleAsync());

    protected async Task<HashSet<Guid>> AssignedAgenciesAsync(string reference)
        => (await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().LeadAssignments.AsNoTracking()
            .Where(a => a.LeadId == s.GetRequiredService<AppDbContext>().PublicLeads.Where(l => l.ReferenceCode == reference).Select(l => l.Id).First())
            .Select(a => a.AgencyId).ToListAsync())).ToHashSet();

    protected Task<int> LeadCountAsync()
        => Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PublicLeads.CountAsync());
}
