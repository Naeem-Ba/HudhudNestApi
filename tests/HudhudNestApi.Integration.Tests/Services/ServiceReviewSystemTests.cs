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
    private Guid _inspectionOffering;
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
            categories = new[] { "Verification", "Inspection" },
            governorateIds = new[] { _damascus },
            experience = "Ten years of property document checks in Damascus.",
            companyName = "Damascus Verify LLC",
            licenseNumber = "LIC-123",
            termsAccepted = true,
        }), HttpStatusCode.Created);
        await ReadJson(await AdminClient.PostAsJsonAsync(
            $"/api/admin/service-providers/applications/{application.GetProperty("id").GetGuid()}/approve",
            new { approvedCategories = new[] { "Verification", "Inspection" }, approvedGovernorateIds = new[] { _damascus }, verificationLevel = "BusinessVerified", note = "ok" }),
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
        var inspection = await ReadJson(await ProviderClient.PostAsJsonAsync("/api/ServiceOfferings",
            new { category = "Inspection", title = "Engineering inspection", description = "Site inspection", estimatedDurationDays = 2 }),
            HttpStatusCode.Created);
        _inspectionOffering = inspection.GetProperty("id").GetGuid();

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
    private async Task<Guid> RequestAsync(Guid? offering = null)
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
            new { propertyId = property, serviceOfferingId = offering ?? _offering, requesterNote = "Please check the deed." }),
            HttpStatusCode.Created);
        return created.GetProperty("id").GetGuid();
    }

    private async Task<Guid> AcceptedAsync(Guid? offering = null)
    {
        var id = await RequestAsync(offering);
        await ReadJson(await ProviderClient.PutAsJsonAsync($"/api/ServiceRequests/{id}/accept", new { providerNote = "ok" }), HttpStatusCode.OK);
        return id;
    }

    private async Task<Guid> ScheduledAsync()
    {
        var id = await AcceptedAsync();
        await ReadJson(await ProviderClient.PutAsJsonAsync($"/api/ServiceRequests/{id}/schedule", new { scheduledAt = DateTime.UtcNow.AddDays(2) }), HttpStatusCode.OK);
        return id;
    }

    private async Task<Guid> CompletedAsync(Guid? offering = null)
    {
        var id = await AcceptedAsync(offering);
        await ReadJson(await ProviderClient.PutAsJsonAsync($"/api/ServiceRequests/{id}/complete", new { }), HttpStatusCode.OK);
        return id;
    }

    private async Task<Guid> ProviderIdAsync() => await _factory.InScopeAsync(async services =>
        await services.GetRequiredService<AppDbContext>().ServiceProviders.Select(p => p.Id).SingleAsync());

    private async Task<Guid> ReviewAsync(int rating, string? comment = null, object? criteria = null, Guid? offering = null)
    {
        var id = await CompletedAsync(offering);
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

        string Report(string reason, string? note = null) => JsonSerializer.Serialize(new { reason, note });
        StringContent Json(string body) => new(body, System.Text.Encoding.UTF8, "application/json");
        var url = $"/api/ServiceProviders/reviews/{review}/report";

        // Every report attempt counts against the caller's own limit, so each refusal below uses a fresh account.
        var accounts = 0;
        async Task<HttpClient> Fresh() => _factory.AuthedClient((await _factory.SeedUserAsync($"reporter{++accounts}")).AccessToken);

        Assert.Equal(HttpStatusCode.Unauthorized, (await _factory.CreateClient().PostAsync(url, Json(Report("Abusive")))).StatusCode);
        // The reviewer cannot report their own review.
        Assert.Equal(HttpStatusCode.Conflict, (await CustomerClient.PostAsync(url, Json(Report("Abusive")))).StatusCode);
        // A reason from the fixed list is required; "Other" also needs a note; unknown codes and over-long notes are refused.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await (await Fresh()).PostAsync(url, Json("{}"))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await (await Fresh()).PostAsync(url, Json(Report("Other")))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await (await Fresh()).PostAsync(url, Json(Report("Other", "   ")))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await (await Fresh()).PostAsync(url, Json(Report("Spam", new string('x', 501))))).StatusCode);
        Assert.Contains((await (await Fresh()).PostAsync(url, Json(Report("NotAReason")))).StatusCode, new[] { HttpStatusCode.BadRequest, HttpStatusCode.UnprocessableEntity });
        Assert.Equal(HttpStatusCode.NotFound, (await (await Fresh()).PostAsync($"/api/ServiceProviders/reviews/{Guid.NewGuid()}/report", Json(Report("Abusive")))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await reporter.PostAsync(url, Json(Report("FalseOrNotACustomer", "This customer never used the service")))).StatusCode);
        // One report per user per review.
        Assert.Equal(HttpStatusCode.Conflict, (await reporter.PostAsync(url, Json(Report("Spam")))).StatusCode);

        // A report alone hides nothing.
        var summary = await ReadJson(await _factory.CreateClient().GetAsync($"/api/ServiceProviders/{provider}/reviews/summary"), HttpStatusCode.OK);
        Assert.Equal(1, summary.GetProperty("count").GetInt32());

        // The queue is admin-only.
        Assert.Equal(HttpStatusCode.Forbidden, (await CustomerClient.GetAsync("/api/admin/service-requests/review-reports")).StatusCode);
        var queue = await ReadJson(await AdminClient.GetAsync("/api/admin/service-requests/review-reports?status=Open"), HttpStatusCode.OK);
        Assert.Single(queue.EnumerateArray());
        var reportId = queue[0].GetProperty("id").GetGuid();
        Assert.Equal("FalseOrNotACustomer", queue[0].GetProperty("reason").GetString());
        Assert.Equal("This customer never used the service", queue[0].GetProperty("note").GetString());

        Assert.Equal(HttpStatusCode.Forbidden, (await reporter.PutAsJsonAsync($"/api/admin/service-requests/review-reports/{reportId}/resolve", new { hideReview = true, note = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await AdminClient.PutAsJsonAsync($"/api/admin/service-requests/review-reports/{reportId}/resolve", new { hideReview = true })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await AdminClient.PutAsJsonAsync($"/api/admin/service-requests/review-reports/{reportId}/resolve", new { hideReview = true, note = "wrong target" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AdminClient.PutAsJsonAsync($"/api/admin/service-requests/review-reports/{reportId}/resolve", new { hideReview = false })).StatusCode); // already resolved

        summary = await ReadJson(await _factory.CreateClient().GetAsync($"/api/ServiceProviders/{provider}/reviews/summary"), HttpStatusCode.OK);
        Assert.Equal(0, summary.GetProperty("count").GetInt32());
        Assert.Equal(HttpStatusCode.NotFound, (await reporter.PostAsJsonAsync($"/api/ServiceProviders/reviews/{review}/report", new { reason = "Abusive" })).StatusCode);

        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.Action == AuditActions.ServiceReviewReportResolvedByAdmin));
            return 0;
        });
    }

    [Fact(DisplayName = "Rating by category: each category has its own count and average (average only from 3 reviews), a category never leaks into another, hidden reviews count nowhere, the list can be filtered by category")]
    public async Task Categories_AreIndependent()
    {
        await ReviewAsync(5, "a", offering: _offering);
        await ReviewAsync(4, "b", offering: _offering);
        var hiddenLater = await ReviewAsync(1, "c", offering: _offering);
        await ReviewAsync(3, "d", offering: _offering);
        await ReviewAsync(2, "inspection", offering: _inspectionOffering);
        var provider = await ProviderIdAsync();
        var anonymous = _factory.CreateClient();

        async Task<JsonElement> Summary() => await ReadJson(await anonymous.GetAsync($"/api/ServiceProviders/{provider}/reviews/summary"), HttpStatusCode.OK);
        JsonElement Category(JsonElement summary, string name) =>
            summary.GetProperty("categories").EnumerateArray().Single(c => c.GetProperty("category").GetString() == name);

        var summary = await Summary();
        Assert.Equal(5, summary.GetProperty("count").GetInt32());                         // the overall view still covers everything
        var verification = Category(summary, "Verification");
        Assert.Equal(4, verification.GetProperty("count").GetInt32());
        Assert.Equal(13.0 / 4, verification.GetProperty("average").GetDouble(), 3);
        var inspection = Category(summary, "Inspection");
        Assert.Equal(1, inspection.GetProperty("count").GetInt32());
        Assert.Equal(JsonValueKind.Null, inspection.GetProperty("average").ValueKind);    // one review is not an average
        Assert.Equal(2, summary.GetProperty("categories").GetArrayLength());              // categories without reviews are absent

        async Task<int[]> Ratings(string category) => (await ReadJson(await anonymous.GetAsync($"/api/ServiceProviders/{provider}/reviews?category={category}&sort=Highest"), HttpStatusCode.OK))
            .EnumerateArray().Select(x => x.GetProperty("rating").GetInt32()).ToArray();
        Assert.Equal(new[] { 5, 4, 3, 1 }, await Ratings("Verification"));
        Assert.Equal(new[] { 2 }, await Ratings("Inspection"));
        Assert.Empty(await Ratings("Legal"));

        await ReadJson(await AdminClient.PutAsJsonAsync($"/api/admin/service-requests/reviews/{hiddenLater}/visibility",
            new { hidden = true, reason = "abusive" }), HttpStatusCode.OK);
        summary = await Summary();
        verification = Category(summary, "Verification");
        Assert.Equal(3, verification.GetProperty("count").GetInt32());
        Assert.Equal(4.0, verification.GetProperty("average").GetDouble());               // (5+4+3)/3, the hidden 1-star is gone
        Assert.Equal(1, Category(summary, "Inspection").GetProperty("count").GetInt32()); // untouched
        Assert.Equal(new[] { 5, 4, 3 }, await Ratings("Verification"));
    }

    private async Task<Guid> ReviewByAsync(SeededUser user, int rating)
    {
        var property = await _factory.InScopeAsync(async services =>
        {
            var id = await _factory.SeedPropertyAsync(user.Id);
            await services.GetRequiredService<AppDbContext>().Properties.Where(p => p.Id == id).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.GovernorateId, _damascus).SetProperty(p => p.IsPublished, true));
            return id;
        });
        var client = _factory.AuthedClient(user.AccessToken);
        var created = await ReadJson(await client.PostAsJsonAsync("/api/ServiceRequests",
            new { propertyId = property, serviceOfferingId = _offering, requesterNote = "check" }), HttpStatusCode.Created);
        var id = created.GetProperty("id").GetGuid();
        await ReadJson(await ProviderClient.PutAsJsonAsync($"/api/ServiceRequests/{id}/accept", new { providerNote = "ok" }), HttpStatusCode.OK);
        await ReadJson(await ProviderClient.PutAsJsonAsync($"/api/ServiceRequests/{id}/complete", new { }), HttpStatusCode.OK);
        var review = await ReadJson(await client.PostAsJsonAsync($"/api/ServiceRequests/{id}/review", new { rating }), HttpStatusCode.Created);
        return review.GetProperty("id").GetGuid();
    }

    [Fact(DisplayName = "Limits: reporting reviews and posting reviews have separate daily buckets, so neither can use up the other")]
    public async Task ReportAndReviewLimits_AreSeparate()
    {
        var other = await _factory.SeedUserAsync("other-customer");
        var otherClient = _factory.AuthedClient(other.AccessToken);

        // The customer uses up every review slot (5 a day) ...
        var customerReviews = new List<Guid>();
        for (var i = 0; i < 5; i++) customerReviews.Add(await ReviewAsync(4, $"r{i}"));
        var sixth = await CompletedAsync();
        Assert.Equal(HttpStatusCode.TooManyRequests, (await CustomerClient.PostAsJsonAsync($"/api/ServiceRequests/{sixth}/review", new { rating = 4 })).StatusCode);

        // ... and can still report someone else's review.
        var othersReview = await ReviewByAsync(other, 2);
        Assert.Equal(HttpStatusCode.NoContent, (await CustomerClient.PostAsJsonAsync(
            $"/api/ServiceProviders/reviews/{othersReview}/report", new { reason = "Spam" })).StatusCode);

        // The other user uses up their report slots (5 attempts a day, on the customer's reviews) ...
        var codes = new List<HttpStatusCode>();
        foreach (var review in customerReviews.Concat(customerReviews.Take(1)))
            codes.Add((await otherClient.PostAsJsonAsync($"/api/ServiceProviders/reviews/{review}/report", new { reason = "Spam" })).StatusCode);
        Assert.Equal(5, codes.Count(c => c == HttpStatusCode.NoContent));
        Assert.Equal(HttpStatusCode.TooManyRequests, codes[^1]);

        // ... and can still rate: their review slots are untouched.
        var next = await ReviewByAsync(other, 5);
        Assert.NotEqual(Guid.Empty, next);
    }

    private async Task<int> NoticeCountAsync(Guid user, NotificationType type) => await _factory.InScopeAsync(async services =>
        await services.GetRequiredService<AppDbContext>().Notifications.CountAsync(n => n.RecipientId == user && n.Type == type));

    [Fact(DisplayName = "Notifications: starting a request tells the customer once, linked to that request, in their language; completing tells them once with the rating invitation; repeats and parallel taps never duplicate")]
    public async Task StartAndCompleteNotifications_AreLinked_Localized_AndNotDuplicated()
    {
        await _factory.InScopeAsync(async services =>
        {
            await services.GetRequiredService<AppDbContext>().UserAccounts.Where(u => u.Id == _customer.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.PreferredLanguage, "de").SetProperty(u => u.PreferredLanguageSetAt, (DateTime?)DateTime.UtcNow));
            return 0;
        });
        var id = await ScheduledAsync();
        Assert.Equal(0, await NoticeCountAsync(_customer.Id, NotificationType.ServiceRequestStarted));

        var taps = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => ProviderClient.PutAsync($"/api/ServiceRequests/{id}/start", null)));
        Assert.DoesNotContain(taps, r => (int)r.StatusCode >= 500);
        Assert.Contains(taps, r => r.StatusCode == HttpStatusCode.OK);
        Assert.NotEqual(HttpStatusCode.OK, (await ProviderClient.PutAsync($"/api/ServiceRequests/{id}/start", null)).StatusCode);   // already in progress

        var started = await _factory.InScopeAsync(async services => await services.GetRequiredService<AppDbContext>().Notifications
            .Where(n => n.RecipientId == _customer.Id && n.Type == NotificationType.ServiceRequestStarted).ToListAsync());
        var one = Assert.Single(started);
        Assert.Equal(id, one.RelatedEntityId);
        Assert.Contains("begonnen", one.Message);                                  // German, the customer's language
        Assert.Equal(0, await NoticeCountAsync(_provider.Id, NotificationType.ServiceRequestStarted));   // never the provider

        await ReadJson(await ProviderClient.PutAsJsonAsync($"/api/ServiceRequests/{id}/complete", new { }), HttpStatusCode.OK);
        Assert.NotEqual(HttpStatusCode.OK, (await ProviderClient.PutAsJsonAsync($"/api/ServiceRequests/{id}/complete", new { })).StatusCode);
        var completed = await _factory.InScopeAsync(async services => await services.GetRequiredService<AppDbContext>().Notifications
            .Where(n => n.RecipientId == _customer.Id && n.Type == NotificationType.ServiceRequestCompleted).ToListAsync());
        var done = Assert.Single(completed);
        Assert.Equal(id, done.RelatedEntityId);
        Assert.True(done.Message.Contains("bewerten"), done.Message);                                 // the rating invitation, in German
    }

    [Fact(DisplayName = "Notifications: a customer who switched the services category off is not notified of the start")]
    public async Task StartNotification_RespectsPreferences()
    {
        await _factory.InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<AppDbContext>();
            db.NotificationPreferences.Add(new HudhudNestApi.Domain.Notifications.Entities.NotificationPreference
            {
                UserId = _customer.Id,
                MutedCategories = ["services"],
            });
            await db.SaveChangesAsync();
            return 0;
        });
        var id = await ScheduledAsync();
        await ReadJson(await ProviderClient.PutAsync($"/api/ServiceRequests/{id}/start", null), HttpStatusCode.OK);
        Assert.Equal(0, await NoticeCountAsync(_customer.Id, NotificationType.ServiceRequestStarted));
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
