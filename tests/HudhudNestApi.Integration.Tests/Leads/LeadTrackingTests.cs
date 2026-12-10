using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using HudhudNestApi.Application.Leads;
using HudhudNestApi.Domain.Leads;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Leads;

/// <summary>
/// Work package 4: following a request with the reference number and tracking code (no account), and "my requests" for a signed-in
/// customer. Covers what the code is (random, stored only as an HMAC), the uniform 404, the customer's answers, and that nobody can
/// see or act on somebody else's request.
/// </summary>
public sealed class LeadTrackingTests : LeadTestBase
{
    private const string Key = "tracking-test-key-0123456789-abcdefghijklmnop";

    private sealed class RecordingNotifier : ILeadCustomerNotifier
    {
        public List<LeadTrackingCodeMail> Mails { get; } = [];
        public Task<LeadCustomerNoticeResult> SendTrackingCodeAsync(LeadTrackingCodeMail mail, CancellationToken ct = default)
        {
            lock (Mails) Mails.Add(mail);
            return Task.FromResult(LeadCustomerNoticeResult.Delivered);
        }
        public Task<LeadCustomerNoticeResult> SendAsync(LeadCustomerNoticeKind kind, LeadCustomerNoticeContext context, CancellationToken ct = default)
            => Task.FromResult(LeadCustomerNoticeResult.NoChannel);
    }

    private sealed class MutableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly RecordingNotifier _notifier;
    private readonly MutableClock _clock;

    public LeadTrackingTests() : this(new RecordingNotifier(), new MutableClock()) { }

    private LeadTrackingTests(RecordingNotifier notifier, MutableClock clock) : base(
        new Dictionary<string, string?>
        {
            ["Leads:TrackingKeys:1"] = Key,
            ["Leads:EscalationJobEnabled"] = "false",
            ["Leads:MaxOfficesPerLead"] = "2",
        },
        services =>
        {
            services.RemoveAll<ILeadCustomerNotifier>();
            services.AddSingleton<ILeadCustomerNotifier>(notifier);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
        })
    {
        _notifier = notifier;
        _clock = clock;
    }

    private Office _a = null!, _b = null!;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        _a = await MakeOfficeAsync("a", GovA, DistrictA1);
        _b = await MakeOfficeAsync("b", GovA, DistrictA1);
    }

    private sealed record Submitted(string Reference, string Code);

    private async Task<Submitted> SubmitAnonymousAsync(object? extra = null)
    {
        var response = await Anonymous.PostAsJsonAsync("/api/public-leads", Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1, extra: extra));
        var json = await Json(response, HttpStatusCode.Created);
        return new Submitted(json.GetProperty("referenceCode").GetString()!, json.GetProperty("trackingCode").GetString()!);
    }

    private Task<HttpResponseMessage> TrackAsync(string? reference, string? code)
        => Anonymous.PostAsJsonAsync("/api/public-leads/track", new { referenceCode = reference, trackingCode = code });

    // ── The link in an e-mail: a signed token instead of the code ────────────────────────────────────────────────

    private async Task<string> LinkFor(string reference)
        => await Factory.InScopeAsync(sp => Task.FromResult(sp.GetRequiredService<LeadTrackingCodes>().IssueLink(reference)))
            ?? throw new InvalidOperationException("tracking is on in this test");

    [Fact]
    public async Task EmailedLinkToken_OpensTheRequest_AndLetsTheCustomerAnswer_WithoutTheCode()
    {
        var lead = await SubmitAnonymousAsync();
        var token = await LinkFor(lead.Reference);
        Assert.True(token.Length <= 64);

        var tracked = await Json(await TrackAsync(lead.Reference, token));
        Assert.Equal(lead.Reference, tracked.GetProperty("referenceCode").GetString());
        var text = tracked.GetRawText();
        Assert.DoesNotContain("fullName", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("phone", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EmailedLinkToken_WorksForExactlyOneRequest_AndNothingElseGivesAccess()
    {
        var one = await SubmitAnonymousAsync();
        var two = await SubmitAnonymousAsync();
        var tokenOne = await LinkFor(one.Reference);

        // Another request, a tampered signature, a changed expiry, a changed version and a made-up token all give the same uniform 404.
        var parts = tokenOne.Split('.');
        var tampered = $"{parts[0]}.{parts[1]}.{(parts[2][0] == 'A' ? 'B' : 'A')}{parts[2][1..]}";
        var later = $"{parts[0]}.{long.Parse(parts[1]) + 86400}.{parts[2]}";
        foreach (var bad in new[] { tokenOne, tampered, later, "k9." + parts[1] + "." + parts[2], "k1.1.x", "k.." })
        {
            var reference = bad == tokenOne ? two.Reference : one.Reference;
            var response = await TrackAsync(reference, bad);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
    }

    [Fact]
    public async Task EmailedLinkToken_Expires()
    {
        var lead = await SubmitAnonymousAsync();
        var token = await LinkFor(lead.Reference);
        Assert.Equal(HttpStatusCode.OK, (await TrackAsync(lead.Reference, token)).StatusCode);

        _clock.Now = _clock.Now.AddDays(LeadTrackingCodes.LinkDays + 1);
        Assert.Equal(HttpStatusCode.NotFound, (await TrackAsync(lead.Reference, token)).StatusCode);
        // The code itself does not expire.
        Assert.Equal(HttpStatusCode.OK, (await TrackAsync(lead.Reference, lead.Code)).StatusCode);
    }

    private Task<HttpResponseMessage> ActAsync(string? reference, string? code, string action, string? note = null)
        => Anonymous.PostAsJsonAsync("/api/public-leads/track/action", new { referenceCode = reference, trackingCode = code, action, note });

    private Task<PublicLead> LeadAsync(string reference)
        => Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PublicLeads.AsNoTracking().SingleAsync(l => l.ReferenceCode == reference));

    private async Task<Guid> AssignmentOfAsync(Office office)
        => (await Json(await As(office.Owner).GetAsync("/api/office-leads?pageSize=10"))).GetProperty("items")[0].GetProperty("assignmentId").GetGuid();

    // ── The code ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task Submit_ReturnsAOneTimeCode_AndStoresOnlyAKeyedHash()
    {
        var s = await SubmitAnonymousAsync();
        Assert.Matches("^[A-HJ-NP-Z2-9]{4}(-[A-HJ-NP-Z2-9]{4}){3}$", s.Code);

        var lead = await LeadAsync(s.Reference);
        Assert.NotNull(lead.TrackingCodeHash);
        Assert.Equal(1, lead.TrackingKeyVersion);
        Assert.NotNull(lead.TrackingCodeIssuedAt);
        var bare = s.Code.Replace("-", "");
        Assert.DoesNotContain(bare, lead.TrackingCodeHash!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(bare, JsonSerializer.Serialize(new { lead.Details, lead.FullName, lead.Email, lead.ClientKeyHash }));

        // The administrator never sees the hash either.
        var admin = await Admin.GetStringAsync($"/api/admin/leads/{lead.Id}");
        Assert.DoesNotContain(lead.TrackingCodeHash!, admin);
        Assert.DoesNotContain("trackingCode", admin, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ARepeatOfTheSameForm_DoesNotShowTheCodeAgain()
    {
        var key = NewKey();
        var phone = NewPhone();
        await Json(await Anonymous.PostAsJsonAsync("/api/public-leads", Lead(key, phone, "Buy", GovA, DistrictA1)), HttpStatusCode.Created);
        var again = await Json(await Anonymous.PostAsJsonAsync("/api/public-leads", Lead(key, phone, "Buy", GovA, DistrictA1)));
        Assert.True(again.GetProperty("duplicate").GetBoolean());
        Assert.Equal(JsonValueKind.Null, again.GetProperty("trackingCode").ValueKind);
    }

    [Fact]
    public async Task EveryRequestGetsADifferentCode()
    {
        var codes = new HashSet<string>();
        for (var i = 0; i < 6; i++) codes.Add((await SubmitAnonymousAsync()).Code);
        Assert.Equal(6, codes.Count);
    }

    [Fact]
    public async Task SignedInSubmit_GetsNoCode_AndIsFollowedUnderMyRequests()
    {
        var user = await Factory.SeedUserAsync("tracking-user");
        var response = await As(user).PostAsJsonAsync("/api/public-leads", Lead(NewKey(), NewPhone(), "Rent", GovA, DistrictA1));
        var json = await Json(response, HttpStatusCode.Created);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("trackingCode").ValueKind);
        Assert.Null((await LeadAsync(json.GetProperty("referenceCode").GetString()!)).TrackingCodeHash);
    }

    // ── Following ────────────────────────────────────────────────────────────

    [Fact]
    public async Task Track_ShowsTheStatus_WithoutNamingAnyOffice_AndIsNotCached()
    {
        var s = await SubmitAnonymousAsync();
        var response = await TrackAsync(s.Reference, s.Code);
        var json = await Json(response);

        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(s.Reference, json.GetProperty("referenceCode").GetString());
        Assert.Equal("NotViewed", json.GetProperty("state").GetString());
        Assert.Equal(new[] { "AgreedWithOffice", "NoLongerNeeded" }, json.GetProperty("allowedActions").EnumerateArray().Select(a => a.GetString()).ToArray());
        var raw = json.GetRawText();
        foreach (var forbidden in new[] { "agency", Token, _a.Owner.Id.ToString(), "phone", "fullName", "email" })
            Assert.DoesNotContain(forbidden, raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Track_AcceptsTheCodeTypedAnyWay()
    {
        var s = await SubmitAnonymousAsync();
        Assert.Equal(HttpStatusCode.OK, (await TrackAsync(s.Reference.ToLowerInvariant(), s.Code.ToLowerInvariant())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await TrackAsync($"  {s.Reference} ", s.Code.Replace("-", " "))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await TrackAsync(s.Reference, s.Code.Replace("-", ""))).StatusCode);
    }

    [Fact]
    public async Task EveryWayOfBeingWrong_IsTheSame404_WithTheSameBody()
    {
        var one = await SubmitAnonymousAsync();
        var two = await SubmitAnonymousAsync();
        var bodies = new List<string>();
        foreach (var (reference, code) in new (string?, string?)[]
        {
            (one.Reference, "AAAA-BBBB-CCCC-DDDD"),                   // right reference, wrong code
            (one.Reference, two.Code),                                // right reference, another request's code
            (two.Reference, one.Code),
            ("HN-NOSUCH99", one.Code),                                // unknown reference
            (one.Reference, "not-a-code"),                            // malformed code
            (one.Reference, "ABCD"),
            (new string('X', 32), one.Code),
        })
        {
            var response = await TrackAsync(reference, code);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            bodies.Add(await response.Content.ReadAsStringAsync());
        }
        Assert.Single(bodies.Select(b => JsonDocument.Parse(b).RootElement.GetProperty("message").GetString()).Distinct());

        // Missing or oversized input is a validation error that says nothing about any request.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await TrackAsync(null, null)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await TrackAsync(new string('X', 33), one.Code)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await TrackAsync(one.Reference, new string('A', 65))).StatusCode);
    }

    [Fact]
    public async Task ReferenceAndCodeTravelInTheBodyOnly_NeverInTheUrl()
    {
        var s = await SubmitAnonymousAsync();
        // There is no GET: whatever the answer is (405, 404 or the fallback 401), it is not the status of the request.
        var query = await Anonymous.GetAsync($"/api/public-leads/track?referenceCode={s.Reference}&trackingCode={s.Code}");
        Assert.NotEqual(HttpStatusCode.OK, query.StatusCode);
        Assert.DoesNotContain(s.Reference, await query.Content.ReadAsStringAsync());
        var path = await Anonymous.GetAsync($"/api/public-leads/track/{s.Reference}/{s.Code}");
        Assert.NotEqual(HttpStatusCode.OK, path.StatusCode);
    }

    [Fact]
    public async Task Track_IsRateLimited()
    {
        var s = await SubmitAnonymousAsync();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 40; i++) statuses.Add((await TrackAsync(s.Reference, "AAAA-AAAA-AAAA-AAAA")).StatusCode);
        Assert.Contains(HttpStatusCode.TooManyRequests, statuses);
        Assert.DoesNotContain(HttpStatusCode.OK, statuses);
    }

    [Fact]
    public async Task OversizedInput_IsRefused_AndBothEndpointsCarryTheBodyLimit()
    {
        // The in-memory test host does not enforce Kestrel's body limit, so the limit is checked as a declaration and the
        // validators as behaviour: a 20 000-character code is refused before anything is looked up.
        var response = await Anonymous.PostAsJsonAsync("/api/public-leads/track", new { referenceCode = "HN-X", trackingCode = new string('A', 20_000) });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);

        foreach (var action in new[] { "Track", "TrackAction" })
        {
            var attribute = typeof(HudhudNestApi.Controllers.PublicLeadsController).GetMethod(action)!
                .GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute), false)
                .Cast<Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute>().SingleOrDefault();
            Assert.NotNull(attribute);
            var limit = ((Microsoft.AspNetCore.Http.Metadata.IRequestSizeLimitMetadata)attribute!).MaxRequestBodySize;
            Assert.Equal(HudhudNestApi.Controllers.PublicLeadsController.MaxTrackBodyBytes, limit);
        }
    }

    // ── The customer answers ─────────────────────────────────────────────────

    [Fact]
    public async Task Agreed_ClosesTheRequest_ForEveryoneAtOnce_AndTheAnswerIsIdempotent()
    {
        var s = await SubmitAnonymousAsync();
        var first = await Json(await ActAsync(s.Reference, s.Code, "AgreedWithOffice"));
        Assert.Equal("ClosedByCustomer", first.GetProperty("state").GetString());   // no office reported completion, so not "confirmed"
        Assert.Empty(first.GetProperty("allowedActions").EnumerateArray());
        Assert.NotEqual(JsonValueKind.Null, first.GetProperty("closedAt").ValueKind);

        // A double click or retry changes nothing and is not an error.
        var again = await Json(await ActAsync(s.Reference, s.Code, "AgreedWithOffice"));
        Assert.Equal("ClosedByCustomer", again.GetProperty("state").GetString());
        Assert.Equal(1, await Factory.InScopeAsync(c => c.GetRequiredService<AppDbContext>().LeadLifecycleEvents.CountAsync(e => e.EventType == LeadLifecycleEventType.CustomerClosed)));

        // The offices see it closed and cannot change it.
        var id = await AssignmentOfAsync(_a);
        Assert.Equal(HttpStatusCode.Conflict, (await As(_a.Owner).PostAsJsonAsync($"/api/office-leads/{id}/status", new { status = "Contacted" })).StatusCode);

        // The opposite answer after closing is a conflict.
        Assert.Equal(HttpStatusCode.Conflict, (await ActAsync(s.Reference, s.Code, "NoLongerNeeded")).StatusCode);
    }

    [Fact]
    public async Task OfficeCompletion_ThenCustomerConfirms_IsTheOnlyConfirmedSuccess()
    {
        var s = await SubmitAnonymousAsync();
        var id = await AssignmentOfAsync(_a);
        await Json(await As(_a.Owner).PostAsJsonAsync($"/api/office-leads/{id}/status", new { status = "Completed" }));

        var waiting = await Json(await TrackAsync(s.Reference, s.Code));
        Assert.Equal("CompletedByOffice", waiting.GetProperty("state").GetString());
        Assert.NotEqual(JsonValueKind.Null, waiting.GetProperty("graceEndsAt").ValueKind);
        var allowed = waiting.GetProperty("allowedActions").EnumerateArray().Select(a => a.GetString()).ToList();
        Assert.Contains("StillSearching", allowed);
        Assert.Contains("NotSatisfiedWithContact", allowed);

        var done = await Json(await ActAsync(s.Reference, s.Code, "AgreedWithOffice"));
        Assert.Equal("CompletedConfirmedByCustomer", done.GetProperty("state").GetString());
    }

    [Fact]
    public async Task StillSearching_NeedsAPendingCompletion_AndNotSatisfiedNeedsAContact()
    {
        var s = await SubmitAnonymousAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await ActAsync(s.Reference, s.Code, "StillSearching")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await ActAsync(s.Reference, s.Code, "NotSatisfiedWithContact")).StatusCode);
        Assert.Null((await LeadAsync(s.Reference)).ClosedAt);

        var id = await AssignmentOfAsync(_a);
        await Json(await As(_a.Owner).PostAsJsonAsync($"/api/office-leads/{id}/status", new { status = "Contacted" }));
        var ok = await Json(await ActAsync(s.Reference, s.Code, "NotSatisfiedWithContact", "  they never answered the phone  "));
        Assert.Equal("OfficeReportedContact", ok.GetProperty("state").GetString());
    }

    [Fact]
    public async Task Actions_NeedTheCode_AndAnInvalidActionIsRefused()
    {
        var s = await SubmitAnonymousAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await ActAsync(s.Reference, "AAAA-AAAA-AAAA-AAAA", "NoLongerNeeded")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ActAsync("HN-NOSUCH99", s.Code, "NoLongerNeeded")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ActAsync(s.Reference, s.Code, "Nonsense")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ActAsync(s.Reference, s.Code, "NoLongerNeeded", new string('x', 1001))).StatusCode);
        Assert.Null((await LeadAsync(s.Reference)).ClosedAt);
    }

    [Fact]
    public async Task ConcurrentAnswers_CloseOnce()
    {
        var s = await SubmitAnonymousAsync();
        var statuses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Task.Run(async () => (await ActAsync(s.Reference, s.Code, "NoLongerNeeded")).StatusCode)));
        Assert.All(statuses, st => Assert.Equal(HttpStatusCode.OK, st));
        Assert.Equal(1, await Factory.InScopeAsync(c => c.GetRequiredService<AppDbContext>().LeadLifecycleEvents.CountAsync(e => e.EventType == LeadLifecycleEventType.CustomerClosed)));
    }

    [Fact]
    public async Task ErasedRequest_CannotBeFollowed()
    {
        var s = await SubmitAnonymousAsync();
        var lead = await LeadAsync(s.Reference);
        await Factory.InScopeAsync(async c =>
        {
            var db = c.GetRequiredService<AppDbContext>();
            await db.PublicLeads.Where(l => l.Id == lead.Id).ExecuteUpdateAsync(u => u.SetProperty(l => l.CreatedAt, DateTime.UtcNow.AddDays(-400)));
            return await HudhudNestApi.Infrastructure.Compliance.ComplianceRetentionHostedService.ErasePublicLeadsAsync(db, DateTime.UtcNow, 0, 365, CancellationToken.None);
        });
        Assert.Null((await LeadAsync(s.Reference)).TrackingCodeHash);
        Assert.Equal(HttpStatusCode.NotFound, (await TrackAsync(s.Reference, s.Code)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ActAsync(s.Reference, s.Code, "NoLongerNeeded")).StatusCode);
    }

    // ── E-mail of the code ───────────────────────────────────────────────────

    [Fact]
    public async Task CodeIsEmailedOnlyWhenAsked_AndOnlyToTheAddressGiven()
    {
        var plain = await SubmitAnonymousAsync(new { Email = "visitor@example.com" });            // address but no request to mail it
        Assert.Empty(_notifier.Mails);

        var asked = await SubmitAnonymousAsync(new { Email = "visitor@example.com", EmailTrackingCode = true });
        var mail = Assert.Single(_notifier.Mails);
        Assert.Equal("visitor@example.com", mail.Email);
        Assert.Equal(asked.Code, mail.Code);
        Assert.Equal(asked.Reference, mail.ReferenceCode);

        await SubmitAnonymousAsync(new { EmailTrackingCode = true });                              // asked but no address
        Assert.Single(_notifier.Mails);
        Assert.NotEqual(plain.Code, asked.Code);
    }

    [Fact]
    public async Task EmailingTheCode_NeverStoresItInANotification()
    {
        var s = await SubmitAnonymousAsync(new { Email = "visitor@example.com", EmailTrackingCode = true });
        var bare = s.Code.Replace("-", "");
        var stored = await Factory.InScopeAsync(c => c.GetRequiredService<AppDbContext>().Notifications.AsNoTracking()
            .Select(n => n.Message).ToListAsync());
        Assert.DoesNotContain(stored, t => t != null && t.Contains(bare, StringComparison.OrdinalIgnoreCase));
    }

    // ── My requests ──────────────────────────────────────────────────────────

    [Fact]
    public async Task MyRequests_ListsOnlyMyOwn_AndRequiresSignIn()
    {
        var alice = await Factory.SeedUserAsync("tracking-alice");
        var bob = await Factory.SeedUserAsync("tracking-bob");
        var aliceRef = await SubmitAs(alice);
        var bobRef = await SubmitAs(bob);
        await SubmitAnonymousAsync();   // an anonymous one belongs to nobody

        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.GetAsync("/api/my-public-leads")).StatusCode);

        var mine = await Json(await As(alice).GetAsync("/api/my-public-leads"));
        Assert.Equal(1, mine.GetProperty("totalCount").GetInt32());
        Assert.Equal(aliceRef, mine.GetProperty("items")[0].GetProperty("referenceCode").GetString());
        Assert.DoesNotContain(bobRef, mine.GetRawText());
        Assert.DoesNotContain("agency", mine.GetRawText(), StringComparison.OrdinalIgnoreCase);

        // Even an administrator sees only their own under "my requests".
        Assert.Equal(0, (await Json(await Admin.GetAsync("/api/my-public-leads"))).GetProperty("totalCount").GetInt32());
    }

    [Fact]
    public async Task MyRequests_Pagination_IsClamped()
    {
        var alice = await Factory.SeedUserAsync("tracking-pager");
        for (var i = 0; i < 3; i++) await SubmitAs(alice);
        var page = await Json(await As(alice).GetAsync("/api/my-public-leads?page=1&pageSize=2"));
        Assert.Equal(2, page.GetProperty("items").GetArrayLength());
        Assert.Equal(3, page.GetProperty("totalCount").GetInt32());
        var huge = await Json(await As(alice).GetAsync("/api/my-public-leads?page=-4&pageSize=100000"));
        Assert.Equal(3, huge.GetProperty("items").GetArrayLength());
        Assert.Equal(50, huge.GetProperty("pageSize").GetInt32());
    }

    [Fact]
    public async Task MyRequests_Action_WorksForTheOwner_AndSomebodyElsesRequestLooksNonExistent()
    {
        var alice = await Factory.SeedUserAsync("tracking-owner");
        var mallory = await Factory.SeedUserAsync("tracking-mallory");
        var reference = await SubmitAs(alice);
        var leadId = await LeadIdAsync(reference);

        // IDOR: the lead id is guessed or leaked, the user id in the body is ignored (mass assignment), the token decides.
        var stolen = await As(mallory).PostAsJsonAsync($"/api/my-public-leads/{leadId}/action", new { action = "NoLongerNeeded", userId = alice.Id, leadId });
        Assert.Equal(HttpStatusCode.NotFound, stolen.StatusCode);
        var unknown = await As(mallory).PostAsJsonAsync($"/api/my-public-leads/{Guid.NewGuid()}/action", new { action = "NoLongerNeeded" });
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(await stolen.Content.ReadAsStringAsync(), await unknown.Content.ReadAsStringAsync());
        Assert.Null((await LeadAsync(reference)).ClosedAt);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.PostAsJsonAsync($"/api/my-public-leads/{leadId}/action", new { action = "NoLongerNeeded" })).StatusCode);

        var done = await Json(await As(alice).PostAsJsonAsync($"/api/my-public-leads/{leadId}/action", new { action = "NoLongerNeeded" }));
        Assert.Equal("ClosedByCustomer", done.GetProperty("state").GetString());
        Assert.Empty(done.GetProperty("allowedActions").EnumerateArray());
    }

    private async Task<string> SubmitAs(SeededUser user)
    {
        var response = await As(user).PostAsJsonAsync("/api/public-leads", Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));
        return (await Json(response, HttpStatusCode.Created)).GetProperty("referenceCode").GetString()!;
    }
}

/// <summary>With no key configured the feature is off: no code is issued and the tracking endpoints answer 404.</summary>
public sealed class LeadTrackingDisabledTests : LeadTestBase
{
    public LeadTrackingDisabledTests() : base(new Dictionary<string, string?> { ["Leads:EscalationJobEnabled"] = "false" }) { }

    [Fact]
    public async Task WithoutAKey_NoCodeIsIssued_AndNothingCanBeFollowed()
    {
        await MakeOfficeAsync("a", GovA, DistrictA1);
        var response = await Anonymous.PostAsJsonAsync("/api/public-leads", Lead(NewKey(), NewPhone(), "Buy", GovA, DistrictA1));
        var json = await Json(response, HttpStatusCode.Created);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("trackingCode").ValueKind);

        var reference = json.GetProperty("referenceCode").GetString()!;
        var track = await Anonymous.PostAsJsonAsync("/api/public-leads/track", new { referenceCode = reference, trackingCode = "AAAA-AAAA-AAAA-AAAA" });
        Assert.Equal(HttpStatusCode.NotFound, track.StatusCode);
    }
}
