using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using HudhudNestApi.Application.Auth.Models;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Common.Security;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Agencies.Enums;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Domain.Moderation.Entities;
using HudhudNestApi.Domain.Moderation.Enums;
using HudhudNestApi.Domain.Services.Entities;
using HudhudNestApi.Domain.Services.Enums;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Infrastructure.Identity.Services;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Investments;
using HudhudNestApi.Integration.Tests.TestInfrastructure;

namespace HudhudNestApi.Integration.Tests.RegionalAdministration;

/// <summary>
/// Regional administration P1 over real HTTP and a real PostgreSQL database. Three governorates, a central
/// administrator with a verified second factor, and helpers that seed one resource of each kind. Province administrators
/// are always made through the assignment endpoints, so no test starts from a state the API could not produce.
/// </summary>
public abstract class RegionalTestBase : IAsyncLifetime
{
    protected const string Reason = "Checked by an automated test.";

    internal InvestmentApiTestFactory Factory { get; private set; } = null!;
    protected TestClock Clock { get; } = new();
    protected HttpClient Http { get; private set; } = null!;
    protected int Damascus { get; private set; }
    protected int Homs { get; private set; }
    protected int Aleppo { get; private set; }
    protected SeededUser Central { get; private set; } = null!;

    /// <summary>The second central administrator an activation needs.</summary>
    protected SeededUser SecondCentral { get; private set; } = null!;

    protected virtual IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        ["RegionalAdministration:Enabled"] = "true",
        ["RegionalAdministration:OfficeApprovalRequired"] = "true",
        ["RegionalAdministration:RiskCasesEnabled"] = "true",
    };

    protected virtual void Configure(IServiceCollection services) { }

    public virtual async Task InitializeAsync()
    {
        Factory = new InvestmentApiTestFactory(Settings, services =>
        {
            services.RemoveAll<IHostedService>();
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            Configure(services);
        });
        await Factory.PrepareDatabaseAsync();
        (Damascus, Homs, Aleppo) = await Factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            Governorate[] places = [Governorate.Create("دمشق", "Damascus"), Governorate.Create("حمص", "Homs"), Governorate.Create("حلب", "Aleppo")];
            db.Governorates.AddRange(places);
            await db.SaveChangesAsync();
            await services.GetRequiredService<ICommonLookupService>().RefreshAllAsync();
            return (places[0].Id, places[1].Id, places[2].Id);
        });
        Http = Factory.CreateClient();
        Central = await CentralAdminAsync();
        SecondCentral = await CentralAdminAsync();
    }

    public Task DisposeAsync()
    {
        Factory.Dispose();
        return Task.CompletedTask;
    }

    // ── People ───────────────────────────────────────────────────────────

    protected async Task<SeededUser> CentralAdminAsync()
    {
        var user = await Factory.SeedUserAsync("central", "Admin");
        await EnrolAsync(user.Id);
        return user with { AccessToken = await TokenAsync(user.Id) };
    }

    /// <summary>Marks the second factor as set up. The real TOTP flow has its own test.</summary>
    protected Task EnrolAsync(Guid userId, bool enrolled = true) => DbAsync(db =>
        db.Users.IgnoreQueryFilters().Where(u => u.Id == userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.TwoFactorEnabled, enrolled)));

    /// <summary>
    /// A token as the API signs it, for the account's CURRENT stamp and roles. <paramref name="mfaAge"/> changes only the
    /// time claim, which the token service always sets to now.
    /// </summary>
    protected Task<string> TokenAsync(Guid userId, bool mfa = true, TimeSpan? mfaAge = null, params string[] roles) =>
        Factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
            string[] actual = roles.Length > 0 ? roles : await db.UserRoles.Where(r => r.UserId == userId)
                .Join(db.Roles, r => r.RoleId, r => r.Id, (_, r) => r.Name!).ToArrayAsync();
            var token = services.GetRequiredService<ITokenService>().GenerateAccessToken(
                new AccessTokenSubject(userId, user.Email, user.UserName, user.SecurityStamp), actual, mfa);
            if (mfaAge is not { } age) return token;

            var options = services.GetRequiredService<IOptions<JwtOptions>>().Value;
            var original = new JwtSecurityTokenHandler().ReadJwtToken(token);
            var claims = original.Claims.Where(c => c.Type is not (CustomClaimTypes.MfaVerifiedAt or "exp" or "iss" or "aud"))
                .Append(new Claim(CustomClaimTypes.MfaVerifiedAt, (DateTimeOffset.UtcNow - age).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture), ClaimValueTypes.Integer64));
            return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(options.Issuer, options.Audience, claims, expires: original.ValidTo,
                signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(options.Key)), SecurityAlgorithms.HmacSha256)));
        });

    protected sealed record ProvinceAdmin(Guid Id, Guid AssignmentId, string Token);

    protected async Task<ProvinceAdmin> ProvinceAdminAsync(int governorateId)
    {
        var user = await Factory.SeedUserAsync("province", "User");
        return await AppointAsync(user.Id, governorateId);
    }

    /// <summary>Two central approvals, then the person's own enrolment with the permit and a real authenticator code.</summary>
    protected async Task<ProvinceAdmin> AppointAsync(Guid userId, int governorateId)
    {
        var created = await AssignAsync(userId, governorateId);
        await ActivateAsync(created, userId);
        return new ProvinceAdmin(userId, Id(created), await TokenAsync(userId));
    }

    protected async Task<JsonElement> AssignAsync(Guid userId, int governorateId, bool acknowledged = true) => await OkAsync(await PostAsync(
        "/api/admin/regional/assignments", new { userId, governorateId, reason = Reason, localInterestAcknowledged = acknowledged }), HttpStatusCode.Created);

    protected static object AccessBody(JsonElement assignment, string kind = "FirstActivation", Guid? replaces = null) => new
    {
        expectedVersion = Version(assignment),
        kind,
        channel = "SupportTicket",
        method = "InPerson",
        reference = "HR-2026-001",
        replacesAssignmentId = replaces,
        reason = Reason,
    };

    protected Task<HttpResponseMessage> OpenAccessAsync(JsonElement assignment, string kind = "FirstActivation", Guid? replaces = null, string? token = null) =>
        PostAsync($"/api/admin/regional/assignments/{Id(assignment)}/access-requests", AccessBody(assignment, kind, replaces), token);

    protected Task<HttpResponseMessage> ApproveAccessAsync(JsonElement request, string? token = null, Guid? key = null) => PostAsync(
        $"/api/admin/regional/access-requests/{Id(request)}/approve",
        new { expectedVersion = Version(request), method = "CallbackToKnownNumber", reference = "CALL-77", reason = Reason }, token ?? SecondCentral.AccessToken, key);

    /// <summary>The permit after both approvals.</summary>
    protected async Task<string> PermitAsync(JsonElement assignment, string kind = "FirstActivation", Guid? replaces = null)
    {
        var request = await OkAsync(await OpenAccessAsync(assignment, kind, replaces), HttpStatusCode.Created);
        return (await OkAsync(await ApproveAccessAsync(request))).GetProperty("permitCode").GetString()!;
    }

    protected async Task<HttpResponseMessage> EnrolWithPermitAsync(Guid userId, string permit)
    {
        var token = await TokenAsync(userId, mfa: false);
        var setup = await PostAsync("/api/auth/mfa/setup", new { permit }, token);
        if (setup.StatusCode != HttpStatusCode.OK) return setup;
        var secret = (await OkAsync(setup)).GetProperty("secret").GetString()!;
        return await PostAsync("/api/auth/mfa/confirm", new { code = Totp(secret), permit }, token);
    }

    protected async Task<JsonElement> ActivateAsync(JsonElement assignment, Guid? userId = null, Guid? replaces = null)
    {
        var person = userId ?? assignment.GetProperty("userId").GetGuid();
        await OkAsync(await EnrolWithPermitAsync(person, await PermitAsync(assignment, replaces: replaces)));
        return await AssignmentAsync(Id(assignment));
    }

    protected async Task<JsonElement> AssignmentAsync(Guid id) =>
        (await OkAsync(await GetAsync("/api/admin/regional/assignments?pageSize=100"))).GetProperty("items").EnumerateArray().Single(a => Id(a) == id);

    // ── Resources ────────────────────────────────────────────────────────

    protected async Task<Guid> OwnerAsync() => (await Factory.SeedUserAsync("owner", "User")).Id;

    protected Task<Guid> PropertyAsync(Guid ownerId, int? governorateId, Guid? agencyId = null, bool published = true, string? title = null, Guid? agentId = null) =>
        DbAsync(async db =>
        {
            var property = Property.Create(title ?? $"Listing {Guid.NewGuid():N}", "A listing created by an automated test.", ownerId, ListingType.ForSale);
            property.GovernorateId = governorateId;
            property.City = "Test city";
            if (agencyId is not null) property.SetAgency(agencyId);
            if (agentId is not null) db.Entry(property).Property(nameof(Property.AgentId)).CurrentValue = agentId;
            db.Properties.Add(property);
            db.Entry(property).Property(nameof(Property.IsPublished)).CurrentValue = published;
            await db.SaveChangesAsync();
            return property.Id;
        });

    protected async Task<Guid> StayAsync(Guid ownerId, int? governorateId, Guid? agencyId = null, string title = "Stay")
    {
        var id = await Factory.InScopeAsync(services => ShortStaySeed.SeedListingAsync(services, ownerId, title));
        await DbAsync(db => db.ShortStayListings.Where(l => l.Id == id).ExecuteUpdateAsync(s =>
            s.SetProperty(l => l.GovernorateId, governorateId).SetProperty(l => l.AgencyId, agencyId)));
        return id;
    }

    protected Task<Guid> AgencyAsync(Guid ownerId, int? governorateId, AgencyApprovalStatus status = AgencyApprovalStatus.Approved, string? name = null) =>
        DbAsync(async db =>
        {
            var slug = $"office-{Guid.NewGuid():N}"[..20];
            var agency = Agency.Create(name ?? $"Office {slug}", slug, ownerId, "SY", DateTime.UtcNow);
            agency.GovernorateId = governorateId;
            if (status != AgencyApprovalStatus.Approved) agency.RequireApproval();
            if (status == AgencyApprovalStatus.Rejected) agency.DecideApproval(false, DateTime.UtcNow);
            db.Agencies.Add(agency);
            await db.SaveChangesAsync();
            return agency.Id;
        });

    protected Task<Guid> ProviderAsync(Guid userId, int? headquarters, params int[] serviceAreas) => DbAsync(async db =>
    {
        var provider = Domain.Services.Entities.ServiceProvider.Create(userId, null, $"Provider {Guid.NewGuid():N}"[..20], null, "secret@example.test", "+963900000001", DateTime.UtcNow);
        provider.SetApprovedScope([ServiceCategory.Cleaning], serviceAreas, DateTime.UtcNow);
        if (headquarters is { } h) provider.SetHeadquarters(h, DateTime.UtcNow);
        db.ServiceProviders.Add(provider);
        await db.SaveChangesAsync();
        return provider.Id;
    });

    protected Task<Guid> ApplicationAsync(Guid applicantId, int? headquarters, params int[] serviceAreas) => DbAsync(async db =>
    {
        var application = ServiceProviderApplication.Submit(applicantId, ServiceProviderApplicantType.Individual, "Applicant", "Applicant Name",
            "secret@example.test", "+963900000002", [ServiceCategory.Cleaning], serviceAreas, "Ten years of experience in cleaning.", null, null, true, DateTime.UtcNow);
        if (headquarters is { } h) application.DeclareHeadquarters(h);
        db.ServiceProviderApplications.Add(application);
        await db.SaveChangesAsync();
        return application.Id;
    });

    protected Task<Guid> ReportAsync(Guid reporterId, Guid propertyId, ListingReportReason reason = ListingReportReason.Fraud) => DbAsync(async db =>
    {
        var property = await db.Properties.AsNoTracking().SingleAsync(p => p.Id == propertyId);
        var report = ListingReport.Submit(reporterId, propertyId, property.OwnerId, property.Title, reason, "The photos belong to another flat.", null, DateTime.UtcNow);
        db.ListingReports.Add(report);
        await db.SaveChangesAsync();
        return report.Id;
    });

    // ── Database ─────────────────────────────────────────────────────────

    protected Task<T> DbAsync<T>(Func<AppDbContext, Task<T>> action) =>
        Factory.InScopeAsync(services => action(services.GetRequiredService<AppDbContext>()));

    protected Task<uint> VersionOfAsync<T>(Guid id) where T : class => DbAsync(async db =>
    {
        var entity = await db.Set<T>().FindAsync(id);
        return (uint)db.Entry(entity!).Property("xmin").CurrentValue!;
    });

    protected Task<bool> IsPublishedAsync(Guid propertyId) =>
        DbAsync(db => db.Properties.Where(p => p.Id == propertyId).Select(p => p.IsPublished).SingleAsync());

    // ── HTTP ─────────────────────────────────────────────────────────────

    protected async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body, string? token, Guid? key = null, bool withKey = true)
    {
        using var request = new HttpRequestMessage(method, url);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (withKey && method != HttpMethod.Get) request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString());
        if (body is not null) request.Content = body as HttpContent ?? JsonContent.Create(body);
        return await Http.SendAsync(request);
    }

    protected Task<HttpResponseMessage> GetAsync(string url, string? token = null) => SendAsync(HttpMethod.Get, url, null, token ?? Central.AccessToken);

    protected Task<HttpResponseMessage> PostAsync(string url, object body, string? token = null, Guid? key = null) =>
        SendAsync(HttpMethod.Post, url, body, token ?? Central.AccessToken, key);

    protected static async Task<JsonElement> OkAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{response.RequestMessage?.RequestUri}: expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        return string.IsNullOrWhiteSpace(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    protected static async Task FailsAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await OkAsync(response, status);
        Assert.Equal(code, body.GetProperty("code").GetString());
    }

    protected static Guid Id(JsonElement element) => element.GetProperty("id").GetGuid();
    protected static uint Version(JsonElement element) => element.GetProperty("version").GetUInt32();
    protected static int Total(JsonElement page) => page.GetProperty("total").GetInt32();

    protected static object Command(uint version, string code = "FAKE_LISTING", string reason = Reason) =>
        new { expectedVersion = version, reasonCode = code, reason };

    protected async Task<HttpResponseMessage> HideAsync(Guid propertyId, string token, Guid? key = null) => await PostAsync(
        $"/api/provincial/listings/property/{propertyId}/hide", Command(await VersionOfAsync<Property>(propertyId)), token, key);

    protected async Task<HttpResponseMessage> RestoreAsync(Guid propertyId, string token) => await PostAsync(
        $"/api/provincial/listings/property/{propertyId}/restore", Command(await VersionOfAsync<Property>(propertyId), "ISSUE_RESOLVED"), token);

    /// <summary>RFC 6238, written here so that the service is not checked against itself.</summary>
    protected static string Totp(string base32Secret)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in base32Secret)
        {
            buffer = (buffer << 5) | alphabet.IndexOf(c);
            bits += 5;
            if (bits >= 8) { bytes.Add((byte)((buffer >> (bits - 8)) & 0xFF)); bits -= 8; }
        }
        var message = BitConverter.GetBytes(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        if (BitConverter.IsLittleEndian) Array.Reverse(message);
        var hash = HMACSHA1.HashData(bytes.ToArray(), message);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }
}

/// <summary>The wall clock plus an offset a test can move.</summary>
public sealed class TestClock : TimeProvider
{
    public TimeSpan Offset { get; set; }
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + Offset;
}
