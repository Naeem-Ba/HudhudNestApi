using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Administration.Enums;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Services.Entities;
using HudhudNestApi.Domain.Services.Enums;
using HudhudNestApi.Domain.ShortStay.Entities;

namespace HudhudNestApi.Integration.Tests.RegionalAdministration;

/// <summary>
/// Section 20, Authorization and Security. The routes come from the running application, so a new regional action is
/// tested here without anyone remembering to add it.
/// </summary>
public sealed class ProvincialScopeTests : RegionalTestBase
{
    private sealed record ApiRoute(HttpMethod Method, string Template, string Action, RouteEndpoint Endpoint);

    private List<ApiRoute> Routes(string prefix) =>
        Routes(e => (e.RoutePattern.RawText ?? "").TrimStart('/').StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    private List<ApiRoute> Routes(Func<RouteEndpoint, bool> predicate) => [.. Factory.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints)
        .OfType<RouteEndpoint>().Where(predicate)
        .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Select(m => new ApiRoute(new HttpMethod(m),
            "/" + e.RoutePattern.RawText!.TrimStart('/'), e.Metadata.GetMetadata<ControllerActionDescriptor>()?.ActionName ?? "", e)))
        .DistinctBy(r => (r.Method, r.Template))];

    /// <summary>One set of resources in one governorate, or in none.</summary>
    private sealed record World(Guid Property, Guid Stay, Guid Agency, Guid Provider, Guid Application, Guid Report, Guid Case, Guid Review)
    {
        public Guid For(string template) =>
            template.Contains("listings/{kind}") ? Property
            : template.Contains("agencies") ? Agency
            : template.Contains("provider-applications") ? Application
            : template.Contains("service-providers") ? Provider
            : template.Contains("listing-reports") ? Report
            : template.Contains("moderation/cases") ? Case
            : template.Contains("service-reviews") ? Review
            : throw new InvalidOperationException($"No test resource for {template}. Add one: this route must be covered.");
    }

    private async Task<World> SeedAsync(int? governorate, string marker, int? agencySeat = null)
    {
        var (owner, reporter) = (await OwnerAsync(), await OwnerAsync());
        var agency = await AgencyAsync(owner, agencySeat ?? governorate, name: $"{marker} office");
        var property = await PropertyAsync(owner, governorate, title: $"{marker} flat");
        var stay = await StayAsync(owner, governorate, title: $"{marker} stay");
        var provider = await ProviderAsync(await OwnerAsync(), governorate, Damascus, Homs);
        var application = await ApplicationAsync(await OwnerAsync(), governorate, Damascus, Homs);
        var report = await ReportAsync(reporter, property);
        var (item, review) = await DbAsync(async db =>
        {
            var moderation = ModerationCase.Open(new(AdministrativeResourceType.Property, property), "REPORTED", ModerationRiskTier.High, 60, "[]", "test",
                DateTime.UtcNow.AddDays(1), DateTime.UtcNow);
            db.ModerationCases.Add(moderation);
            await db.SaveChangesAsync();
            return (moderation.Id, await SeedReviewAsync(db, provider, reporter));
        });
        return new World(property, stay, agency, provider, application, report, item, review);
    }

    // Only the review matters here; the request behind it is not read by the regional surface.
    internal static Task<Guid> SeedReviewAsync(Infrastructure.Persistence.AppDbContext db, Guid providerId, Guid reviewerId) =>
        SeedRowAsync<ServiceReview>(db, new Dictionary<string, object>
        {
            [nameof(ServiceReview.ServiceProviderId)] = providerId,
            [nameof(ServiceReview.ReviewerId)] = reviewerId,
            ["Rating"] = 1,
        });

    /// <summary>A bare row with defaults in every other required column and without its foreign keys being checked.</summary>
    internal static async Task<Guid> SeedRowAsync<T>(Infrastructure.Persistence.AppDbContext db, IReadOnlyDictionary<string, object> given) where T : class
    {
        var id = Guid.NewGuid();
        await db.Database.OpenConnectionAsync(); // One connection for all three statements.
        await db.Database.ExecuteSqlRawAsync("SET session_replication_role = replica");
        try
        {
            var columns = db.Model.FindEntityType(typeof(T))!.GetProperties().Where(p => p.Name != "xmin").ToList();
            var values = columns.Select(p => p.Name == "Id" ? id
                : given.TryGetValue(p.Name, out var value) ? value
                : p.IsNullable ? null
                : p.ClrType.IsEnum && p.GetColumnType() is "integer" or "smallint" ? Convert.ToInt32(Enum.GetValues(p.ClrType).GetValue(0), System.Globalization.CultureInfo.InvariantCulture)
                : Default(p.ClrType)).ToArray();
            var list = columns.Select((c, i) => (c, i)).Where(x => values[x.i] is not null).ToList();
            var sql = $"INSERT INTO \"{columns[0].DeclaringType.ContainingEntityType.GetTableName()}\" ({string.Join(',', list.Select(x => $"\"{x.c.GetColumnName()}\""))}) "
                + $"VALUES ({string.Join(',', list.Select((_, i) => "{" + i + "}"))})";
            await db.Database.ExecuteSqlRawAsync(sql, list.Select(x => values[x.i]!));
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("SET session_replication_role = DEFAULT");
            await db.Database.CloseConnectionAsync();
        }
        return id;

        static object Default(Type type) => type == typeof(string) ? "" : type == typeof(Guid) ? Guid.NewGuid()
            : type == typeof(DateTime) ? DateTime.UtcNow : type.IsEnum ? Enum.GetName(type, Enum.GetValues(type).GetValue(0)!)! : Activator.CreateInstance(type)!;
    }

    private static string Fill(string template, Guid id) =>
        Regex.Replace(Regex.Replace(template.Replace("{kind}", "property"), @"\{[^}]+:int\}", "1"), @"\{[^}]+\}", id.ToString());

    /// <summary>A body that passes every shape check, so only the scope can refuse the call.</summary>
    private object Body(string template, uint version) => template switch
    {
        _ when template.EndsWith("/start") || template.EndsWith("agencies/{id:guid}/approve") => new { expectedVersion = version },
        _ when template.EndsWith("cases/{id:guid}/decision") => new { expectedVersion = version, outcome = "NoViolation", reasonCode = "NO_VIOLATION", reason = Reason },
        _ when template.EndsWith("/actions") => new { expectedVersion = version, action = "StartReview" },
        _ when template.EndsWith("applications/{id:guid}/approve") => new { expectedVersion = version, categories = new[] { "Cleaning" }, serviceAreaGovernorateIds = new[] { Damascus } },
        _ when template.EndsWith("/visibility") => new { hidden = true, reasonCode = "SAFETY", reason = Reason },
        _ => Command(version),
    };

    private async Task<uint> VersionForAsync(string template, World world) => template switch
    {
        _ when template.Contains("agencies") => await VersionOfAsync<Agency>(world.Agency),
        _ when template.Contains("provider-applications") => await VersionOfAsync<ServiceProviderApplication>(world.Application),
        _ when template.Contains("service-providers") => await VersionOfAsync<Domain.Services.Entities.ServiceProvider>(world.Provider),
        _ when template.Contains("listing-reports") => await VersionOfAsync<Domain.Moderation.Entities.ListingReport>(world.Report),
        _ => await VersionOfAsync<Property>(world.Property),
    };

    private Task<string> SnapshotAsync() => DbAsync(async db => string.Join('|',
        await db.Properties.CountAsync(p => p.IsPublished), await db.AdministrativeDecisions.CountAsync(d => d.ActorRole == "ProvinceAdmin"),
        await db.AdministrativeRestrictions.CountAsync(), await db.ConflictOfInterestReferrals.CountAsync(),
        await db.Agencies.CountAsync(a => a.ApprovalDecidedAt != null), await db.ServiceProviders.CountAsync(p => p.Status == ServiceProviderStatus.Active),
        await db.ServiceProviderApplications.CountAsync(a => a.Status == ServiceProviderApplicationStatus.Pending),
        await db.ModerationCases.CountAsync(c => c.Status == ModerationCaseStatus.Open), await db.ServiceReviews.CountAsync(r => r.IsHidden)));

    /// <summary>The answer without its correlation id: everything else must match (SEC-06).</summary>
    private static async Task<string> ShapeAsync(HttpResponseMessage response)
    {
        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.EnumerateObject()
            .Where(p => !p.Name.Contains("correlation", StringComparison.OrdinalIgnoreCase) && !p.Name.Contains("trace", StringComparison.OrdinalIgnoreCase)
                && !p.Name.Contains("timestamp", StringComparison.OrdinalIgnoreCase)).Select(p => $"{p.Name}={p.Value}");
        return $"{(int)response.StatusCode} {response.Content.Headers.ContentType} {string.Join(';', body)}";
    }

    [Fact(DisplayName = "AZ-01/AZ-10/AZ-11/SEC-06: every route answers the same 404 for elsewhere, unclassified and unknown, and changes nothing")]
    public async Task EveryRoute_IsLimitedToTheGovernorate()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var homs = await SeedAsync(Homs, "Homs");
        var nowhere = await SeedAsync(null, "Nowhere");
        var routes = Routes("api/provincial").Where(r => r.Template.Contains("{id")).ToList();
        Assert.True(routes.Count >= 20, $"Only {routes.Count} routes were found.");
        var before = await SnapshotAsync();

        foreach (var route in routes)
        {
            var body = route.Method == HttpMethod.Get ? null : Body(route.Template, await VersionForAsync(route.Template, homs));
            var elsewhere = await ShapeAsync(await SendAsync(route.Method, Fill(route.Template, homs.For(route.Template)), body, admin.Token));
            body = route.Method == HttpMethod.Get ? null : Body(route.Template, await VersionForAsync(route.Template, nowhere));
            var unclassified = await ShapeAsync(await SendAsync(route.Method, Fill(route.Template, nowhere.For(route.Template)), body, admin.Token));
            var unknown = await ShapeAsync(await SendAsync(route.Method, Fill(route.Template, Guid.NewGuid()), body, admin.Token));

            Assert.True(elsewhere.StartsWith("404 ", StringComparison.Ordinal), $"{route.Method} {route.Template}: {elsewhere}");
            Assert.Equal(unknown, elsewhere);
            Assert.Equal(unknown, unclassified);
        }

        // The other kind of listing, and a referral, which names its resource in the body.
        foreach (var world in new[] { homs, nowhere })
        {
            await FailsAsync(await GetAsync($"/api/provincial/listings/short-stay/{world.Stay}", admin.Token), HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
            var version = await VersionOfAsync<ShortStayListing>(world.Stay);
            await FailsAsync(await PostAsync($"/api/provincial/listings/short-stay/{world.Stay}/hide", Command(version), admin.Token), HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
            foreach (var (type, id) in new[] { ("Property", world.Property), ("ShortStay", world.Stay), ("Agency", world.Agency), ("ServiceProvider", world.Provider), ("ProviderApplication", world.Application) })
                await FailsAsync(await PostAsync("/api/provincial/referrals", new { resourceType = type, resourceId = id, reasonCode = "CONFLICT_DECLARED", reason = Reason }, admin.Token),
                    HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
        }
        Assert.Equal(before, await SnapshotAsync());
    }

    [Fact(DisplayName = "The same routes do work inside the governorate, so the 404s above mean something")]
    public async Task EveryReadRoute_AnswersInsideTheGovernorate()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var world = await SeedAsync(Damascus, "Damascus");
        foreach (var route in Routes("api/provincial").Where(r => r.Template.Contains("{id") && r.Method == HttpMethod.Get))
            await OkAsync(await GetAsync(Fill(route.Template, world.For(route.Template)), admin.Token));
        foreach (var route in Routes("api/provincial").Where(r => r.Template.Contains("{id") && r.Method != HttpMethod.Get))
        {
            var fresh = await SeedAsync(Damascus, "Damascus");
            var answer = await SendAsync(route.Method, Fill(route.Template, fresh.For(route.Template)), Body(route.Template, await VersionForAsync(route.Template, fresh)), admin.Token);
            var text = await answer.Content.ReadAsStringAsync();
            // Either done, or refused by the resource's own state (nothing to restore, not started); never "not found".
            Assert.True(answer.StatusCode is HttpStatusCode.OK or HttpStatusCode.Conflict, $"{route.Template}: {(int)answer.StatusCode} {text}");
        }
    }

    [Fact(DisplayName = "AZ-02/AZ-03/AZ-12: the listing's own governorate decides, not the office's; the seat decides, not the service area")]
    public async Task ScopeComesFromTheRightColumn()
    {
        var damascus = await ProvinceAdminAsync(Damascus);
        var homs = await ProvinceAdminAsync(Homs);
        var owner = await OwnerAsync();
        var agency = await AgencyAsync(owner, Damascus);
        var inHoms = await PropertyAsync(owner, Homs, agency);
        var provider = await ProviderAsync(await OwnerAsync(), Damascus, Damascus, Homs);

        await FailsAsync(await GetAsync($"/api/provincial/agencies/{agency}", homs.Token), HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
        await FailsAsync(await PostAsync($"/api/provincial/agencies/{agency}/suspend", Command(await VersionOfAsync<Agency>(agency)), homs.Token), HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
        await FailsAsync(await HideAsync(inHoms, damascus.Token), HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
        Assert.True(await IsPublishedAsync(inHoms));
        await OkAsync(await GetAsync($"/api/provincial/listings/property/{inHoms}", homs.Token));
        await FailsAsync(await GetAsync($"/api/provincial/service-providers/{provider}", homs.Token), HttpStatusCode.NotFound, "RESOURCE_NOT_FOUND");
        await OkAsync(await GetAsync($"/api/provincial/service-providers/{provider}", damascus.Token));
    }

    [Fact(DisplayName = "AZ-08/SEC-07: searches, totals and dashboards count one governorate only")]
    public async Task ListsAndCounts_DoNotLeak()
    {
        var (damascus, homs) = (await ProvinceAdminAsync(Damascus), await ProvinceAdminAsync(Homs));
        await SeedAsync(Homs, "Unique-Homs");
        await SeedAsync(Homs, "Unique-Homs");
        await SeedAsync(null, "Unclassified");
        await SeedAsync(Damascus, "Unique-Damascus");

        foreach (var list in new[] { "listings?q=Unique-Homs", "listings?kind=short-stay&q=Unique-Homs", "agencies?q=Unique-Homs", "listings?q=Unclassified", "agencies?q=Unclassified" })
        {
            var page = await OkAsync(await GetAsync($"/api/provincial/{list}", damascus.Token));
            Assert.Equal(0, Total(page));
            Assert.Equal(0, page.GetProperty("items").GetArrayLength());
        }
        foreach (var list in new[] { "listings", "listings?kind=short-stay", "agencies", "service-providers", "provider-applications", "listing-reports", "moderation/cases" })
        {
            Assert.Equal(1, Total(await OkAsync(await GetAsync($"/api/provincial/{list}", damascus.Token))));
            Assert.Equal(2, Total(await OkAsync(await GetAsync($"/api/provincial/{list}", homs.Token))));
        }
        for (var i = 0; i < 2; i++) // Alternating, so an answer cached for one would show up for the other.
        {
            Assert.Equal(1, (await OkAsync(await GetAsync("/api/provincial/dashboard", damascus.Token))).GetProperty("openReports").GetInt32());
            Assert.Equal(2, (await OkAsync(await GetAsync("/api/provincial/dashboard", homs.Token))).GetProperty("openReports").GetInt32());
        }
        var response = await GetAsync("/api/provincial/dashboard", homs.Token);
        Assert.True(response.Headers.CacheControl?.NoStore);
    }

    [Fact(DisplayName = "AZ-05/AZ-06: only the right role reaches each surface, and the new role reaches no other administrative endpoint")]
    public async Task RolesAreSeparated()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var outsiders = new List<string>();
        foreach (var role in new[] { "User", "Agent", "AgencyOwner", "AgencyAgent" })
        {
            var user = await Factory.SeedUserAsync("outsider", role);
            outsiders.Add(await TokenAsync(user.Id));
        }

        var provincial = Routes("api/provincial");
        foreach (var route in provincial)
        {
            var url = Fill(route.Template, Guid.NewGuid());
            Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(route.Method, url, new { }, null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(route.Method, url, new { }, Central.AccessToken)).StatusCode);
            foreach (var token in outsiders)
                Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(route.Method, url, new { }, token)).StatusCode);
        }

        // Every action that asks for the central role, wherever its route lives.
        var central = Routes(e => e.Metadata.OfType<IAuthorizeData>().Any(a => (a.Roles ?? "").Split(',', StringSplitOptions.TrimEntries).Contains("Admin")
            && !a.Roles!.Contains("ProvinceAdmin")));
        Assert.True(central.Count > 250, $"Only {central.Count} administrative routes were found.");
        foreach (var route in central)
        {
            var answer = await SendAsync(route.Method, Fill(route.Template, Guid.NewGuid()), new { }, admin.Token);
            if (answer.StatusCode == HttpStatusCode.UnsupportedMediaType) // An upload: routing refuses JSON before anyone asks who is calling.
                answer = await SendAsync(route.Method, Fill(route.Template, Guid.NewGuid()), new MultipartFormDataContent { { new StringContent("x"), "x" } }, admin.Token);
            if (answer.StatusCode == HttpStatusCode.TooManyRequests) // The limiter stands before authorization, so the route's own policy is asked instead.
            {
                Assert.False(await AllowsAsync(route.Endpoint, "ProvinceAdmin"), $"{route.Method} {route.Template} lets a province administrator in.");
                Assert.True(await AllowsAsync(route.Endpoint, "Admin"));
                continue;
            }
            Assert.True(answer.StatusCode == HttpStatusCode.Forbidden, $"{route.Method} {route.Template}: {(int)answer.StatusCode}");
        }
        foreach (var route in Routes("api/admin/regional"))
            foreach (var token in outsiders)
                Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(route.Method, Fill(route.Template, Guid.NewGuid()), new { }, token)).StatusCode);
    }

    private Task<bool> AllowsAsync(RouteEndpoint endpoint, string role) => Factory.InScopeAsync(async services =>
    {
        var policy = await AuthorizationPolicy.CombineAsync(services.GetRequiredService<IAuthorizationPolicyProvider>(),
            endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>());
        var person = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "test"));
        return (await services.GetRequiredService<IAuthorizationService>().AuthorizeAsync(person, null, policy!)).Succeeded;
    });

    [Fact(DisplayName = "A role in the token that the database no longer has opens nothing")]
    public async Task TokenClaims_AreNotTrusted()
    {
        var user = await OwnerAsync();
        await EnrolAsync(user);
        await FailsAsync(await GetAsync("/api/provincial/listings", await TokenAsync(user, roles: ["ProvinceAdmin"])), HttpStatusCode.Forbidden, "PERMISSION_MISSING");
        await FailsAsync(await GetAsync("/api/admin/regional/assignments", await TokenAsync(user, roles: ["Admin"])), HttpStatusCode.Forbidden, "PERMISSION_MISSING");
    }

    [Theory(DisplayName = "AZ-07: a governorate in the query is refused, on every kind of call")]
    [InlineData("governorateId")]
    [InlineData("GovernorateId")]
    [InlineData("scope")]
    [InlineData("actorId")]
    public async Task ScopeParameters_AreRefused(string name)
    {
        var admin = await ProvinceAdminAsync(Damascus);
        foreach (var url in new[] { "dashboard", "listings", "decisions", "me" })
            await FailsAsync(await GetAsync($"/api/provincial/{url}?{name}={Homs}", admin.Token), HttpStatusCode.UnprocessableEntity, "SCOPE_PARAMETER_NOT_ALLOWED");
    }

    [Fact(DisplayName = "SEC-05: extra fields in a body are refused, not ignored")]
    public async Task MassAssignment_IsRefused()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var id = await PropertyAsync(await OwnerAsync(), Damascus);
        var version = await VersionOfAsync<Property>(id);
        foreach (var extra in new[] { "governorateId", "approvalStatus", "authority", "actorRole", "isPublished" })
        {
            var body = new Dictionary<string, object> { ["expectedVersion"] = version, ["reasonCode"] = "SAFETY", ["reason"] = Reason, [extra] = 1 };
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync($"/api/provincial/listings/property/{id}/hide", body, admin.Token)).StatusCode);
        }
        Assert.True(await IsPublishedAsync(id));
    }

    [Fact(DisplayName = "No regional answer carries a phone number, an email address or the reporter")]
    public async Task Answers_CarryNoContactData()
    {
        var admin = await ProvinceAdminAsync(Damascus);
        var world = await SeedAsync(Damascus, "Private");
        await OkAsync(await HideAsync(world.Property, admin.Token));
        var reporter = await DbAsync(db => db.ListingReports.Where(r => r.Id == world.Report).Select(r => r.ReporterUserId).SingleAsync());
        foreach (var url in new[]
        {
            $"listings/property/{world.Property}", $"agencies/{world.Agency}", $"service-providers/{world.Provider}", $"provider-applications/{world.Application}",
            $"listing-reports/{world.Report}", "listings", "agencies", "service-providers", "provider-applications", "listing-reports", "decisions", "me",
        })
        {
            var text = await (await GetAsync($"/api/provincial/{url}", admin.Token)).Content.ReadAsStringAsync();
            Assert.DoesNotContain("@", text);
            Assert.DoesNotContain("+9639", text);
            Assert.DoesNotContain(reporter.ToString(), text);
            Assert.DoesNotMatch("\"[a-zA-Z]*(phone|email|ipAddress)[a-zA-Z]*\"", text);
        }
    }

    [Fact(DisplayName = "AZ-04: central administration reads and decides everywhere, unclassified included")]
    public async Task CentralIsNotLimited()
    {
        var homs = await SeedAsync(Homs, "Homs");
        var nowhere = await SeedAsync(null, "Nowhere");
        foreach (var agency in new[] { homs.Agency, nowhere.Agency })
            await OkAsync(await GetAsync($"/api/admin/regional/agencies/{agency}"));
        foreach (var (type, id) in new[] { ("Property", nowhere.Property), ("ShortStay", nowhere.Stay), ("Agency", nowhere.Agency), ("ServiceProvider", nowhere.Provider), ("ProviderApplication", nowhere.Application) })
        {
            var page = await OkAsync(await GetAsync($"/api/admin/regional/unassigned?type={type}"));
            Assert.Equal([id], page.GetProperty("items").EnumerateArray().Select(Id));
        }
        await OkAsync(await PostAsync($"/api/admin/properties/{nowhere.Property}/take-down", new { reason = Reason }));
        Assert.False(await IsPublishedAsync(nowhere.Property));
        var queue = await OkAsync(await GetAsync("/api/admin/regional/queues/central"));
        Assert.Contains(nowhere.Case, queue.GetProperty("items").EnumerateArray().Select(Id));
    }
}
