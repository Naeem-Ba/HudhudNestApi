using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Domain.Audit.Constants;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Services;

/// <summary>
/// The provider rating system over real HTTP and real Postgres: who may rate, the optional criteria, the average
/// and star distribution (visible reviews only), sorting, abuse reports and the admin queue, and the
/// self-dealing and duplicate guards.
/// </summary>
public sealed class ServiceReviewSystemTests : IAsyncLifetime
{
    private const string ProviderPhone = "+963 11 777 4242";
    private const string ProviderEmail = "provider.contact@example.test";
    private const string SecretCustomerReason = "ProviderNoShow";

    private readonly InvestmentApiTestFactory _factory = new();
    private int _damascus;

    private SeededUser _admin = null!;
    private SeededUser _provider = null!;
    private SeededUser _customer = null!;
    private Guid _property;
    private Guid _offering;
    private HttpClient AdminClient => _factory.AuthedClient(_admin.AccessToken);
    private HttpClient ProviderClient => _factory.AuthedClient(_provider.AccessToken);
    private HttpClient CustomerClient => _factory.AuthedClient(_customer.AccessToken);

    public async Task InitializeAsync()
    {
        await _factory.PrepareDatabaseAsync();
        _damascus = await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            var damascus = Governorate.Create("دمشق", "Damascus", "SY", 1);
            db.Governorates.Add(damascus);
            await db.SaveChangesAsync();
            return damascus.Id;
        });

        _admin = await _factory.SeedUserAsync("admin", "Admin");
        _provider = await _factory.SeedUserAsync("provider");
        _customer = await _factory.SeedUserAsync("customer");

        // Provider is approved through the real onboarding flow.
        var application = await ReadJson(await ProviderClient.PostAsJsonAsync("/api/ServiceProviderApplications", new
        {
            applicantType = "Company",
            displayName = "Damascus Verify Office",
            contactName = "Samir",
            contactEmail = "office@example.test",
            contactPhone = "+963 11 555 1234",
            categories = new[] { "Verification" },
            governorateIds = new[] { _damascus },
            experience = "Ten years of property document checks in Damascus.",
            companyName = "Damascus Verify LLC",
            licenseNumber = "LIC-123",
            termsAccepted = true,
        }), HttpStatusCode.Created);
        await ReadJson(await AdminClient.PostAsJsonAsync(
            $"/api/admin/service-providers/applications/{application.GetProperty("id").GetGuid()}/approve",
            new { approvedCategories = new[] { "Verification" }, approvedGovernorateIds = new[] { _damascus }, verificationLevel = "BusinessVerified", note = "ok" }),
            HttpStatusCode.OK);

        // The contact the customer must receive on request, and must never see in the ad.
        await ReadJson(await ProviderClient.PutAsJsonAsync("/api/ServiceProviders/me", new
        {
            displayName = "Damascus Verify Office",
            bio = "Document checks",
            contactEmail = ProviderEmail,
            contactPhone = ProviderPhone,
        }), HttpStatusCode.OK);

        var offering = await ReadJson(await ProviderClient.PostAsJsonAsync("/api/ServiceOfferings",
            new { category = "Verification", title = "Ownership document check", description = "Deed and registry check", estimatedDurationDays = 3 }),
            HttpStatusCode.Created);
        _offering = offering.GetProperty("id").GetGuid();

        _property = await _factory.InScopeAsync(async services =>
        {
            var id = await _factory.SeedPropertyAsync(_customer.Id);
            var db = services.GetRequiredService<AppDbContext>();
            await db.Properties.Where(p => p.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.GovernorateId, _damascus)
                .SetProperty(p => p.IsPublished, true));
            return id;
        });
    }

    public Task DisposeAsync()
    {
        _factory.Dispose();
        return Task.CompletedTask;
    }

    private static async Task<JsonElement> ReadJson(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {body}");
        return string.IsNullOrWhiteSpace(body) ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    // The API allows one live request per property and service, so each request gets its own property.
    private async Task<Guid> RequestAsync()
    {
        var property = await _factory.InScopeAsync(async services =>
        {
            var id = await _factory.SeedPropertyAsync(_customer.Id);
            var db = services.GetRequiredService<AppDbContext>();
            await db.Properties.Where(p => p.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.GovernorateId, _damascus)
                .SetProperty(p => p.IsPublished, true));
            return id;
        });
        var created = await ReadJson(await CustomerClient.PostAsJsonAsync("/api/ServiceRequests",
            new { propertyId = property, serviceOfferingId = _offering, requesterNote = "Please check the deed." }),
            HttpStatusCode.Created);
        return created.GetProperty("id").GetGuid();
    }

    private async Task<Guid> AcceptedAsync()
    {
        var id = await RequestAsync();
        await ReadJson(await ProviderClient.PutAsJsonAsync($"/api/ServiceRequests/{id}/accept", new { providerNote = "ok" }), HttpStatusCode.OK);
        return id;
    }

    private async Task<Guid> CompletedAsync()
    {
        var id = await AcceptedAsync();
        await ReadJson(await ProviderClient.PutAsJsonAsync($"/api/ServiceRequests/{id}/complete", new { }), HttpStatusCode.OK);
        return id;
    }

    private async Task<Guid> ProviderIdAsync() => await _factory.InScopeAsync(async services =>
        await services.GetRequiredService<AppDbContext>().ServiceProviders.Select(p => p.Id).SingleAsync());

    private async Task<Guid> ReviewAsync(int rating, string? comment = null, object? criteria = null)
    {
        var id = await CompletedAsync();
        var body = new Dictionary<string, object?> { ["rating"] = rating, ["comment"] = comment };
        if (criteria is not null)
            foreach (var p in criteria.GetType().GetProperties()) body[p.Name] = p.GetValue(criteria);
        var created = await ReadJson(await CustomerClient.PostAsJsonAsync($"/api/ServiceRequests/{id}/review", body), HttpStatusCode.Created);
        return created.GetProperty("id").GetGuid();
    }

    [Fact(DisplayName = "Rating: summary gives the visible average, the 1-5 star distribution and per-criterion averages, never counting a hidden review")]
    public async Task Summary_UsesVisibleReviewsOnly()
    {
        await ReviewAsync(5, "excellent", new { qualityRating = 5, punctualityRating = 4, professionalismRating = 5, valueRating = 3, responsivenessRating = 5 });
        await ReviewAsync(4, "good", new { qualityRating = 3, punctualityRating = 2 });
        var abusive = await ReviewAsync(1, "bad");
        var provider = await ProviderIdAsync();
        var anonymous = _factory.CreateClient();

        var summary = await ReadJson(await anonymous.GetAsync($"/api/ServiceProviders/{provider}/reviews/summary"), HttpStatusCode.OK);
        Assert.Equal(3, summary.GetProperty("count").GetInt32());
        Assert.Equal(10.0 / 3, summary.GetProperty("average").GetDouble(), 3);
        Assert.Equal(new[] { 1, 0, 0, 1, 1 }, summary.GetProperty("distribution").EnumerateArray().Select(x => x.GetInt32()).ToArray());
        Assert.Equal(4.0, summary.GetProperty("qualityAverage").GetDouble());          // over the 2 that answered
        Assert.Equal(3.0, summary.GetProperty("punctualityAverage").GetDouble());
        Assert.Equal(5.0, summary.GetProperty("professionalismAverage").GetDouble());  // over the 1 that answered
        Assert.Equal(3.0, summary.GetProperty("valueAverage").GetDouble());

        await ReadJson(await AdminClient.PutAsJsonAsync($"/api/admin/service-requests/reviews/{abusive}/visibility",
            new { hidden = true, reason = "abusive" }), HttpStatusCode.OK);
        summary = await ReadJson(await anonymous.GetAsync($"/api/ServiceProviders/{provider}/reviews/summary"), HttpStatusCode.OK);
        Assert.Equal(2, summary.GetProperty("count").GetInt32());
        Assert.Equal(4.5, summary.GetProperty("average").GetDouble());
        Assert.Equal(new[] { 0, 0, 0, 1, 1 }, summary.GetProperty("distribution").EnumerateArray().Select(x => x.GetInt32()).ToArray());
    }

    [Fact(DisplayName = "Rating: an empty provider has a null average and an all-zero distribution")]
    public async Task Summary_EmptyProvider()
    {
        var summary = await ReadJson(await _factory.CreateClient().GetAsync($"/api/ServiceProviders/{await ProviderIdAsync()}/reviews/summary"), HttpStatusCode.OK);
        Assert.Equal(0, summary.GetProperty("count").GetInt32());
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("average").ValueKind);
        Assert.Equal(new[] { 0, 0, 0, 0, 0 }, summary.GetProperty("distribution").EnumerateArray().Select(x => x.GetInt32()).ToArray());
    }

    [Fact(DisplayName = "Rating: reviews list sorts newest, highest and lowest")]
    public async Task Reviews_Sort()
    {
        await ReviewAsync(3, "mid");
        await ReviewAsync(5, "top");
        await ReviewAsync(1, "low");
        var provider = await ProviderIdAsync();
        var anonymous = _factory.CreateClient();

        async Task<int[]> Ratings(string sort) => (await ReadJson(await anonymous.GetAsync($"/api/ServiceProviders/{provider}/reviews?sort={sort}"), HttpStatusCode.OK))
            .EnumerateArray().Select(x => x.GetProperty("rating").GetInt32()).ToArray();

        Assert.Equal(new[] { 1, 5, 3 }, await Ratings("Newest"));
        Assert.Equal(new[] { 5, 3, 1 }, await Ratings("Highest"));
        Assert.Equal(new[] { 1, 3, 5 }, await Ratings("Lowest"));
    }

    [Fact(DisplayName = "Rating guards: not before completion, only the requester, once per request, criteria 1-5, never by the provider about themselves")]
    public async Task Guards()
    {
        var done = await CompletedAsync();
        var open = await AcceptedAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await CustomerClient.PostAsJsonAsync($"/api/ServiceRequests/{open}/review", new { rating = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ProviderClient.PostAsJsonAsync($"/api/ServiceRequests/{done}/review", new { rating = 5 })).StatusCode);
        var stranger = await _factory.SeedUserAsync("stranger");
        Assert.Equal(HttpStatusCode.Forbidden, (await _factory.AuthedClient(stranger.AccessToken).PostAsJsonAsync($"/api/ServiceRequests/{done}/review", new { rating = 5 })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().PostAsJsonAsync($"/api/ServiceRequests/{done}/review", new { rating = 5 })).StatusCode);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await CustomerClient.PostAsJsonAsync($"/api/ServiceRequests/{done}/review", new { rating = 6 })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await CustomerClient.PostAsJsonAsync($"/api/ServiceRequests/{done}/review", new { rating = 5, qualityRating = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await CustomerClient.PostAsJsonAsync($"/api/ServiceRequests/{done}/review", new { rating = 5, valueRating = 9 })).StatusCode);

        await ReadJson(await CustomerClient.PostAsJsonAsync($"/api/ServiceRequests/{done}/review", new { rating = 5 }), HttpStatusCode.Created);
        var second = await CustomerClient.PostAsJsonAsync($"/api/ServiceRequests/{done}/review", new { rating = 1 });
        Assert.NotEqual(HttpStatusCode.Created, second.StatusCode);

        // A provider cannot order from themselves, so cannot rate themselves either.
        var ownProperty = await _factory.InScopeAsync(async services =>
        {
            var id = await _factory.SeedPropertyAsync(_provider.Id);
            await services.GetRequiredService<AppDbContext>().Properties.Where(p => p.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.GovernorateId, _damascus).SetProperty(p => p.IsPublished, true));
            return id;
        });
        Assert.Equal(HttpStatusCode.Conflict, (await ProviderClient.PostAsJsonAsync("/api/ServiceRequests",
            new { propertyId = ownProperty, serviceOfferingId = _offering, requesterNote = "self" })).StatusCode);
    }

    [Fact(DisplayName = "Rating concurrency: five parallel submits for one completed request create exactly one review, never a 5xx")]
    public async Task Parallel_DoubleSubmit_CreatesOneReview()
    {
        var parallel = await CompletedAsync();
        var results = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
            CustomerClient.PostAsJsonAsync($"/api/ServiceRequests/{parallel}/review", new { rating = 4 })));
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.DoesNotContain(results, r => (int)r.StatusCode >= 500);
        var summary = await ReadJson(await _factory.CreateClient().GetAsync($"/api/ServiceProviders/{await ProviderIdAsync()}/reviews/summary"), HttpStatusCode.OK);
        Assert.Equal(1, summary.GetProperty("count").GetInt32());
    }

    [Fact(DisplayName = "Rating reports: any other signed-in user can flag once, nothing is hidden by a report, an admin dismisses or hides with audit, hidden reviews cannot be reported")]
    public async Task Reports_AndAdminQueue()
    {
        var review = await ReviewAsync(1, "unfair");
        var provider = await ProviderIdAsync();
        var reporter = _factory.AuthedClient(_provider.AccessToken);

        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().PostAsJsonAsync($"/api/ServiceProviders/reviews/{review}/report", new { reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await CustomerClient.PostAsJsonAsync($"/api/ServiceProviders/reviews/{review}/report", new { reason = "mine" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await reporter.PostAsJsonAsync($"/api/ServiceProviders/reviews/{review}/report", new { reason = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reporter.PostAsJsonAsync($"/api/ServiceProviders/reviews/{Guid.NewGuid()}/report", new { reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await reporter.PostAsJsonAsync($"/api/ServiceProviders/reviews/{review}/report", new { reason = "This customer never used the service" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await reporter.PostAsJsonAsync($"/api/ServiceProviders/reviews/{review}/report", new { reason = "again" })).StatusCode);

        // A report alone hides nothing.
        var summary = await ReadJson(await _factory.CreateClient().GetAsync($"/api/ServiceProviders/{provider}/reviews/summary"), HttpStatusCode.OK);
        Assert.Equal(1, summary.GetProperty("count").GetInt32());

        // The queue is admin-only.
        Assert.Equal(HttpStatusCode.Forbidden, (await CustomerClient.GetAsync("/api/admin/service-requests/review-reports")).StatusCode);
        var queue = await ReadJson(await AdminClient.GetAsync("/api/admin/service-requests/review-reports?status=Open"), HttpStatusCode.OK);
        Assert.Single(queue.EnumerateArray());
        var reportId = queue[0].GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.Forbidden, (await reporter.PutAsJsonAsync($"/api/admin/service-requests/review-reports/{reportId}/resolve", new { hideReview = true, note = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await AdminClient.PutAsJsonAsync($"/api/admin/service-requests/review-reports/{reportId}/resolve", new { hideReview = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await AdminClient.PutAsJsonAsync($"/api/admin/service-requests/review-reports/{reportId}/resolve", new { hideReview = true, note = "wrong target" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AdminClient.PutAsJsonAsync($"/api/admin/service-requests/review-reports/{reportId}/resolve", new { hideReview = false })).StatusCode); // already resolved

        summary = await ReadJson(await _factory.CreateClient().GetAsync($"/api/ServiceProviders/{provider}/reviews/summary"), HttpStatusCode.OK);
        Assert.Equal(0, summary.GetProperty("count").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await reporter.PostAsJsonAsync($"/api/ServiceProviders/reviews/{review}/report", new { reason = "hidden now" })).StatusCode);

        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.ServiceReviewReportResolvedByAdmin));
            return 0;
        });
    }

    [Fact(DisplayName = "Authorization matrix: anonymous, a stranger and the wrong party never read or change someone else's request, and never get a 5xx")]
    public async Task AuthorizationMatrix_NoAccessToOthersRequests()
    {
        var id = await AcceptedAsync();
        var stranger = _factory.AuthedClient((await _factory.SeedUserAsync("stranger")).AccessToken);
        var anonymous = _factory.CreateClient();

        var reads = new[] { $"/api/ServiceRequests/{id}", $"/api/ServiceRequests/{id}/history", $"/api/ServiceRequests/{id}/documents", $"/api/ServiceRequests/{id}/messages" };
        foreach (var url in reads)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url)).StatusCode);
            var denied = (int)(await stranger.GetAsync(url)).StatusCode;
            Assert.True(denied is 403 or 404, $"stranger GET {url} => {denied}");
        }

        // Writes by someone who is not the right party. Provider-only actions by the customer and the stranger,
        // customer-only actions by the provider and the stranger.
        var providerOnly = new[] { "schedule", "start", "complete", "not-completed", "reject", "accept" };
        var customerOnly = new[] { "confirm", "feedback" }; // cancel is allowed to both parties by design (the other side is notified)
        foreach (var action in providerOnly)
            foreach (var (who, client) in new[] { ("customer", CustomerClient), ("stranger", stranger), ("anonymous", anonymous) })
            {
                var status = (int)(await client.PutAsJsonAsync($"/api/ServiceRequests/{id}/{action}", new { reason = "PriceNotAgreed", note = (string?)null, providerNote = "x", scheduledAt = DateTime.UtcNow.AddDays(1) })).StatusCode;
                Assert.True(status is 401 or 403 or 404 or 409 or 422, $"{who} PUT {action} => {status}");
            }
        foreach (var action in customerOnly)
            foreach (var (who, client) in new[] { ("provider", ProviderClient), ("stranger", stranger), ("anonymous", anonymous) })
            {
                var status = (int)(await client.PutAsJsonAsync($"/api/ServiceRequests/{id}/{action}", new { reason = "ProviderNoShow", answer = "Disputed", note = (string?)null })).StatusCode;
                Assert.True(status is 401 or 403 or 404 or 409 or 422, $"{who} PUT {action} => {status}");
            }

        // The request is untouched by all of that.
        var current = await ReadJson(await CustomerClient.GetAsync($"/api/ServiceRequests/{id}"), HttpStatusCode.OK);
        Assert.Equal("Accepted", current.GetProperty("status").GetString());

        // A rating by id for somebody else's request, and the review list of an unknown provider, leak nothing.
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.PostAsJsonAsync($"/api/ServiceRequests/{id}/review", new { rating = 5 })).StatusCode);
        var unknown = await ReadJson(await anonymous.GetAsync($"/api/ServiceProviders/{Guid.NewGuid()}/reviews/summary"), HttpStatusCode.OK);
        Assert.Equal(0, unknown.GetProperty("count").GetInt32());
    }
}
