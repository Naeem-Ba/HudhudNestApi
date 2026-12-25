using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Plans.Constants;
using HudhudNestApi.Domain.Plans.Entities;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.RegionalAdministration;

/// <summary>Section 20, MF-01..MF-08, with a cache whose failures a test can switch on.</summary>
public sealed class RegionalMfaTests : RegionalTestBase
{
    private const string Dashboard = "/api/provincial/dashboard";
    private readonly BrokenInvalidator _cache = new();

    protected override void Configure(IServiceCollection services)
    {
        var real = services.Last(d => d.ServiceType == typeof(IUserSecurityStampCacheInvalidator));
        services.Remove(real);
        services.AddScoped<IUserSecurityStampCacheInvalidator>(sp =>
        {
            _cache.Inner = (IUserSecurityStampCacheInvalidator)(real.ImplementationFactory?.Invoke(sp)
                ?? ActivatorUtilities.CreateInstance(sp, real.ImplementationType!));
            return _cache;
        });
    }

    /// <summary>While down it clears nothing, so the stamp of a revoked token stays in the cache, and throws like Redis being down.</summary>
    private sealed class BrokenInvalidator : IUserSecurityStampCacheInvalidator
    {
        public bool Down { get; set; }
        public IUserSecurityStampCacheInvalidator Inner { get; set; } = null!;
        public Task InvalidateAsync(Guid userId, CancellationToken cancellationToken = default) =>
            Down ? throw new InvalidOperationException("Cache is down.") : Inner.InvalidateAsync(userId, cancellationToken);
    }

    [Theory(DisplayName = "MF-01/MF-04: both surfaces demand the second factor in every mode of the general switch")]
    [InlineData("Off")]
    [InlineData("Observe")]
    [InlineData("Enforce")]
    public async Task SecondFactor_IsAlwaysRequired(string mode)
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var plain = await TokenAsync(admin.Id, mfa: false);
        var centralPlain = await TokenAsync(Central.Id, mfa: false);
        using var other = Factory.WithWebHostBuilder(b => b.UseSetting("Security:AdminMfa:Mode", mode));
        var client = other.CreateClient();
        foreach (var (url, token) in new[] { (Dashboard, plain), ("/api/provincial/listings", plain), ("/api/admin/regional/assignments", centralPlain), ("/api/admin/regional/overview", centralPlain) })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Authorization = new("Bearer", token);
            await FailsAsync(await client.SendAsync(request), HttpStatusCode.Forbidden, "ADMIN_MFA_REQUIRED");
        }
        await OkAsync(await GetAsync(Dashboard, admin.Token));
    }

    [Fact(DisplayName = "MF-01: the role alone, with an assignment still pending, opens nothing but the page that says what is missing")]
    public async Task PendingAssignment_GrantsNothing()
    {
        var user = await OwnerAsync();
        await AssignAsync(user, Damascus);
        await EnrolAsync(user);
        var token = await TokenAsync(user);
        await FailsAsync(await GetAsync(Dashboard, token), HttpStatusCode.Forbidden, "ASSIGNMENT_INACTIVE");
        var me = await OkAsync(await GetAsync("/api/provincial/me", token));
        Assert.Equal("Pending", me.GetProperty("status").GetString());
        Assert.Equal(0, me.GetProperty("permissions").GetArrayLength());
    }

    [Fact(DisplayName = "MF-03: a second factor switched off after the assignment stops the next request")]
    public async Task LosingTheFactor_StopsAccess()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        await OkAsync(await GetAsync(Dashboard, admin.Token));
        await EnrolAsync(admin.Id, enrolled: false);
        await FailsAsync(await GetAsync(Dashboard, admin.Token), HttpStatusCode.Forbidden, "ADMIN_MFA_REQUIRED");
    }

    [Fact(DisplayName = "MF-05: eleven minutes after the code, reading works and sensitive commands ask again, on both surfaces")]
    public async Task SensitiveCommands_NeedAFreshCode()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var id = await PropertyAsync(await OwnerAsync(), Damascus);
        var stale = await TokenAsync(admin.Id, mfaAge: TimeSpan.FromMinutes(11));
        await OkAsync(await GetAsync(Dashboard, stale));
        await FailsAsync(await HideAsync(id, stale), HttpStatusCode.Forbidden, "ADMIN_MFA_STALE");
        await OkAsync(await HideAsync(id, await TokenAsync(admin.Id, mfaAge: TimeSpan.FromMinutes(9))));

        // A time in the future is not fresh, it is wrong.
        await FailsAsync(await PostAsync($"/api/provincial/listings/property/{await PropertyAsync(await OwnerAsync(), Damascus)}/hide", Command(1),
            await TokenAsync(admin.Id, mfaAge: TimeSpan.FromMinutes(-30))), HttpStatusCode.Forbidden, "ADMIN_MFA_STALE");

        var centralStale = await TokenAsync(Central.Id, mfaAge: TimeSpan.FromMinutes(11));
        await OkAsync(await GetAsync("/api/admin/regional/assignments", centralStale));
        await FailsAsync(await PostAsync("/api/admin/regional/assignments", new { userId = await OwnerAsync(), governorateId = Homs, reason = Reason }, centralStale),
            HttpStatusCode.Forbidden, "ADMIN_MFA_STALE");
    }

    [Fact(DisplayName = "MF-06: after a revocation the old token opens nothing, although the cache is down and still holds the old stamp")]
    public async Task Revocation_DoesNotDependOnTheCache()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        await OkAsync(await GetAsync(Dashboard, admin.Token)); // Fills the stamp cache.
        _cache.Down = true;
        await OkAsync(await PostAsync($"/api/admin/regional/assignments/{admin.AssignmentId}/revoke",
            Command(await VersionOfAsync<AdministrativeAssignment>(admin.AssignmentId), "INCIDENT")));

        var answer = await GetAsync(Dashboard, admin.Token);
        Assert.Contains(answer.StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
        Assert.Contains((await GetAsync("/api/provincial/listings", admin.Token)).StatusCode, new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden });
    }

    [Fact(DisplayName = "MF-07/MF-08: the whole path with real sign-in and real codes: enrol, step up, lock-out, and refresh after revocation")]
    public async Task RealSignIn_EndToEnd()
    {
        var user = await Factory.SeedUserAsync("person", "User");
        var created = await AssignAsync(user.Id, Damascus);
        var client = Factory.CreateClient();
        var access = await LoginAsync(client, user);

        // The role is there, so enrolment opens; nothing else does.
        await FailsAsync(await GetAsync(Dashboard, access), HttpStatusCode.Forbidden, "ASSIGNMENT_INACTIVE");
        await FailsAsync(await PostAsync("/api/auth/mfa/setup", new { }, access), HttpStatusCode.Conflict, "ENROLMENT_PERMIT_INVALID");
        var permit = await PermitAsync(created);
        access = await LoginAsync(client, user); // The second approval ended the earlier session.
        var secret = (await OkAsync(await PostAsync("/api/auth/mfa/setup", new { permit }, access))).GetProperty("secret").GetString()!;
        await OkAsync(await PostAsync("/api/auth/mfa/confirm", new { code = Totp(secret), permit }, access));

        // The new factor ended every session, so the person signs in again and proves it.
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(Dashboard, access)).StatusCode);
        access = await LoginAsync(client, user);
        await FailsAsync(await GetAsync(Dashboard, access), HttpStatusCode.Forbidden, "ADMIN_MFA_REQUIRED");
        var stepped = (await OkAsync(await PostAsync("/api/auth/mfa/verify", new { code = Totp(secret) }, access))).GetProperty("accessToken").GetString()!;
        await OkAsync(await GetAsync(Dashboard, stepped));
        var id = await PropertyAsync(await OwnerAsync(), Damascus);
        await OkAsync(await HideAsync(id, stepped));

        // Revoked: the refresh cookie from before cannot bring the role back.
        await OkAsync(await PostAsync($"/api/admin/regional/assignments/{Id(created)}/revoke",
            Command(await VersionOfAsync<AdministrativeAssignment>(Id(created)), "INCIDENT")));
        var refresh = await client.PostAsJsonAsync("/api/auth/refresh", new { });
        if (refresh.StatusCode == HttpStatusCode.OK)
        {
            var renewed = (await OkAsync(refresh)).GetProperty("accessToken").GetString()!;
            Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(Dashboard, renewed)).StatusCode);
            Assert.DoesNotContain("ProvinceAdmin", new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().ReadJwtToken(renewed).ToString());
        }
        else
        {
            Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
        }
    }

    [Fact(DisplayName = "MF-08: guessing codes locks the account for the new role as well")]
    public async Task GuessingCodes_LocksTheAccount()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        HttpStatusCode last = default;
        for (var i = 0; i < 12 && last != HttpStatusCode.Locked && last != HttpStatusCode.TooManyRequests; i++)
            last = (await PostAsync("/api/auth/mfa/verify", new { code = "000000" }, admin.Token)).StatusCode;
        Assert.Contains(last, new[] { HttpStatusCode.Locked, HttpStatusCode.TooManyRequests });
    }

    private static async Task<string> LoginAsync(HttpClient client, SeededUser user)
    {
        var answer = await client.PostAsJsonAsync("/api/auth/login", new { email = user.Email, password = "StrongPass!123" });
        return (await OkAsync(answer)).GetProperty("accessToken").GetString()!;
    }
}

/// <summary>Everything ships switched off.</summary>
public sealed class RegionalSwitchedOffTests : RegionalTestBase
{
    protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>();

    [Fact(DisplayName = "Default configuration: the province surface does not exist, nobody can be activated, and offices are approved as before")]
    public async Task DefaultsChangeNothing()
    {
        var user = await OwnerAsync();
        var created = await AssignAsync(user, Damascus);
        await EnrolAsync(user);
        await FailsAsync(await OpenAccessAsync(created), HttpStatusCode.Conflict, "REGIONAL_ADMINISTRATION_DISABLED");
        var token = await TokenAsync(user);
        foreach (var url in new[] { "me", "dashboard", "listings", "decisions" })
            await FailsAsync(await GetAsync($"/api/provincial/{url}", token), HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");

        var owner = await Factory.SeedUserAsync("owner", "User");
        await DbAsync(async db =>
        {
            var plan = Plan.Create(PlanTiers.Elite, "PRICING.ELITE.NAME", "PRICING.ELITE.TAGLINE", "monthly", 10m, ["PRICING.ELITE.F1"],
                "PRICING.ELITE.CTA", isRecommended: false, displayOrder: 1, listingLimit: null);
            db.Plans.Add(plan);
            (await db.UserAccounts.SingleAsync(u => u.Id == owner.Id)).ActivatePlanByPayment(plan.Id, DateTime.UtcNow.AddDays(30), DateTime.UtcNow);
            return await db.SaveChangesAsync();
        });
        var office = await OkAsync(await PostAsync("/api/agencies", new { name = "An ordinary office", slug = "ordinary-office", countryCode = "SY", governorateId = Damascus }, owner.AccessToken), HttpStatusCode.Created);
        var stored = await DbAsync(db => Task.FromResult(db.Agencies.Single(a => a.OwnerUserId == owner.Id)));
        Assert.True(stored.IsApproved);
        await OkAsync(await SendAsync(HttpMethod.Get, $"/api/agencies/{stored.Slug}", null, null));
        Assert.NotEqual(JsonValueKind.Undefined, office.ValueKind);
        _ = await VersionOfAsync<Property>(await PropertyAsync(owner.Id, Damascus, stored.Id));
    }
}
