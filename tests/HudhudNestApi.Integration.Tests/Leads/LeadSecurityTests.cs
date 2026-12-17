using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Leads;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Integration.Tests.Leads;

/// <summary>Input validation on the server, bot traps, caps and the human check on the anonymous submit endpoint.</summary>
public sealed class LeadValidationTests : LeadTestBase
{
    private async Task<(HttpStatusCode Status, string Body)> Post(object body)
    {
        var response = await Anonymous.PostAsJsonAsync("/api/public-leads", body);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task InvalidInput_IsRefusedOnTheServer_WithClearCodes()
    {
        await MakeOfficeAsync("a", GovA);

        var badPhone = await Post(Lead(NewKey(), "12", "Buy", GovA));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badPhone.Status);
        Assert.Contains("PHONE_NUMBER_INVALID", badPhone.Body);

        var noConsent = await Post(Lead(NewKey(), NewPhone(), "Buy", GovA, consent: false));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noConsent.Status);
        Assert.Contains("CONSENT_REQUIRED", noConsent.Body);

        var noKey = await Post(Lead("", NewPhone(), "Buy", GovA));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noKey.Status);

        var noName = await Post(Lead(NewKey(), NewPhone(), "Buy", GovA, extra: new { FullName = " " }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noName.Status);

        var badEmail = await Post(Lead(NewKey(), NewPhone(), "Buy", GovA, extra: new { Email = "not-an-email" }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badEmail.Status);

        var badBudget = await Post(Lead(NewKey(), NewPhone(), "Buy", GovA, extra: new { BudgetMin = 9, BudgetMax = 3, CurrencyCode = "USD" }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badBudget.Status);

        var noCurrency = await Post(Lead(NewKey(), NewPhone(), "Buy", GovA, extra: new { BudgetMax = 3 }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noCurrency.Status);

        var noPlace = await Post(Lead(NewKey(), NewPhone(), "Buy"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noPlace.Status);

        var longDetails = await Post(Lead(NewKey(), NewPhone(), "Buy", GovA, extra: new { Details = new string('x', 2001) }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, longDetails.Status);

        // A district that does not belong to the chosen governorate.
        var wrongChain = await Post(Lead(NewKey(), NewPhone(), "Buy", GovB, DistrictA1));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongChain.Status);

        Assert.Equal(0, await LeadCountAsync());
    }

    [Fact]
    public async Task ErrorResponses_NeverEchoPersonalData()
    {
        const string name = "Zaynab Unique-Name-77";
        var phone = "7123456";
        var result = await Post(Lead(NewKey(), phone, "Buy", GovA, extra: new { FullName = name, Email = "broken@@mail" }));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, result.Status);
        Assert.DoesNotContain("Unique-Name-77", result.Body);
        Assert.DoesNotContain(phone, result.Body);
        Assert.DoesNotContain("broken@@mail", result.Body);
    }

    [Fact]
    public async Task PhoneIsNormalised_FromDialCodeAndNationalNumber()
    {
        await MakeOfficeAsync("a", GovA);
        await SubmitAsync(Lead(NewKey(), "0944 123 456", "Buy", GovA));
        var lead = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PublicLeads.AsNoTracking().SingleAsync());
        Assert.Equal("+963944123456", lead.PhoneE164);
    }

    [Fact]
    public async Task HoneypotAndInstantSubmit_GetAPlausibleAnswer_ButNothingIsStoredOrSent()
    {
        await MakeOfficeAsync("a", GovA);

        var trap = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, extra: new { Website = "http://spam.example" }));
        var fast = await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, extra: new { FillMilliseconds = 100 }));

        Assert.Matches("^HN-", trap);
        Assert.Matches("^HN-", fast);
        Assert.Equal(0, await LeadCountAsync());
        Assert.Equal(0, await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().Notifications.CountAsync()));

        // A real, slow-enough form is accepted.
        await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, extra: new { FillMilliseconds = 9000 }));
        Assert.Equal(1, await LeadCountAsync());
    }

    [Fact]
    public async Task FieldsOfTheOtherKind_AreNotStored()
    {
        await MakeOfficeAsync("a", GovA);
        await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, extra: new { PersonsCount = 4, RentMonths = 12 }));
        var buy = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PublicLeads.AsNoTracking().SingleAsync());
        Assert.Null(buy.PersonsCount);
        Assert.Null(buy.RentMonths);

        await SubmitAsync(Lead(NewKey(), NewPhone(), "Rent", GovA, extra: new { PersonsCount = 4, RentMonths = 12 }));
        var rent = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PublicLeads.AsNoTracking().SingleAsync(l => l.Kind == HudhudNestApi.Domain.Leads.LeadKind.Rent));
        Assert.Equal(4, rent.PersonsCount);
        Assert.Equal(12, rent.RentMonths);
    }

    [Fact]
    public async Task ClientIpIsNeverStored_OnlyAKeyedHash()
    {
        await MakeOfficeAsync("a", GovA);
        await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));
        var lead = await Factory.InScopeAsync(s => s.GetRequiredService<AppDbContext>().PublicLeads.AsNoTracking().SingleAsync());
        Assert.Matches("^[0-9a-f]{64}$", lead.ClientKeyHash);
    }
}

public sealed class LeadAbuseLimitTests : LeadTestBase
{
    public LeadAbuseLimitTests() : base(new Dictionary<string, string?>
    {
        ["Leads:MaxPerClientHour"] = "3",
        ["Leads:MaxPerPhoneDay"] = "2",
        ["Leads:ChallengeAfterPerClientHour"] = "1000",
    })
    {
    }

    [Fact]
    public async Task OnePhone_CannotFloodTheOffices()
    {
        await MakeOfficeAsync("a", GovA);
        await MakeOfficeAsync("b", GovB);
        var phone = NewPhone();

        await SubmitAsync(Lead(NewKey(), phone, "Buy", GovA));
        await SubmitAsync(Lead(NewKey(), phone, "Buy", GovB));
        var third = await Anonymous.PostAsJsonAsync("/api/public-leads", Lead(NewKey(), phone, "Rent", GovA));

        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Contains("LEAD_PHONE_LIMIT", await third.Content.ReadAsStringAsync());
        Assert.True(third.Headers.RetryAfter is not null);
        Assert.Equal(2, await LeadCountAsync());
    }

    [Fact]
    public async Task OneClient_IsCappedPerHour()
    {
        await MakeOfficeAsync("a", GovA);
        for (var i = 0; i < 3; i++) await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));

        var fourth = await Anonymous.PostAsJsonAsync("/api/public-leads", Lead(NewKey(), NewPhone(), "Buy", GovA));
        Assert.Equal(HttpStatusCode.TooManyRequests, fourth.StatusCode);
        Assert.Contains("LEAD_CLIENT_LIMIT", await fourth.Content.ReadAsStringAsync());
        Assert.Equal(3, await LeadCountAsync());
    }
}

public sealed class LeadChallengeTests : LeadTestBase
{
    private sealed class FakeVerifier : ILeadChallengeVerifier
    {
        public bool IsConfigured => true;
        public string? SiteKey => "site-key-test";
        public Task<bool> VerifyAsync(string? token, string? ipAddress, CancellationToken ct = default) => Task.FromResult(token == "human");
    }

    public LeadChallengeTests() : base(
        new Dictionary<string, string?> { ["Leads:ChallengeAfterPerClientHour"] = "2" },
        services =>
        {
            services.RemoveAll<ILeadChallengeVerifier>();
            services.AddSingleton<ILeadChallengeVerifier, FakeVerifier>();
        })
    {
    }

    [Fact]
    public async Task RepeatedUse_NeedsAHumanCheck_ButTheFirstRequestsDoNot()
    {
        await MakeOfficeAsync("a", GovA);

        await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));
        await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA));

        var blocked = await Anonymous.PostAsJsonAsync("/api/public-leads", Lead(NewKey(), NewPhone(), "Buy", GovA));
        Assert.Equal((HttpStatusCode)428, blocked.StatusCode);
        var body = JsonDocument.Parse(await blocked.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("LEAD_CHALLENGE_REQUIRED", body.GetProperty("code").GetString());
        Assert.Equal("site-key-test", body.GetProperty("siteKey").GetString());
        Assert.Equal(2, await LeadCountAsync());

        var wrong = await Anonymous.PostAsJsonAsync("/api/public-leads", Lead(NewKey(), NewPhone(), "Buy", GovA, extra: new { ChallengeToken = "robot" }));
        Assert.Equal((HttpStatusCode)428, wrong.StatusCode);

        await SubmitAsync(Lead(NewKey(), NewPhone(), "Buy", GovA, extra: new { ChallengeToken = "human" }));
        Assert.Equal(3, await LeadCountAsync());
    }
}

public sealed class SocialLinksApiTests : LeadTestBase
{
    [Fact]
    public async Task NothingIsPublic_UntilAnAdministratorEntersAndEnablesALink()
    {
        var empty = await Json(await Anonymous.GetAsync("/api/site/social-links"));
        Assert.Equal(0, empty.GetArrayLength());

        // The admin screen lists every supported platform, none configured.
        var admin = await Json(await Admin.GetAsync("/api/admin/site/social-links"));
        Assert.Equal(5, admin.GetArrayLength());
        Assert.All(admin.EnumerateArray(), p => Assert.False(p.GetProperty("isConfigured").GetBoolean()));
    }

    [Fact]
    public async Task X_AcceptsTheOfficialAddress_AndRejectsOtherPlatformsAddresses()
    {
        (await Admin.PutAsJsonAsync("/api/admin/site/social-links/X", new { url = "https://x.com/Hudhudnest", isActive = true, sortOrder = 3 })).EnsureSuccessStatusCode();
        var rejected = await Admin.PutAsJsonAsync("/api/admin/site/social-links/X", new { url = "https://www.facebook.com/hudhudnest", isActive = true, sortOrder = 3 });
        Assert.Equal(System.Net.HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
    }

    [Fact]
    public async Task OnlyActiveLinks_AreShown_InTheAdministratorsOrder()
    {
        (await Admin.PutAsJsonAsync("/api/admin/site/social-links/Instagram", new { url = "https://www.instagram.com/hudhudnest", isActive = true, sortOrder = 2 })).EnsureSuccessStatusCode();
        (await Admin.PutAsJsonAsync("/api/admin/site/social-links/Facebook", new { url = "https://www.facebook.com/hudhudnest", isActive = true, sortOrder = 1 })).EnsureSuccessStatusCode();
        (await Admin.PutAsJsonAsync("/api/admin/site/social-links/YouTube", new { url = "https://www.youtube.com/@hudhudnest", isActive = false, sortOrder = 3 })).EnsureSuccessStatusCode();

        var publicLinks = await Json(await Anonymous.GetAsync("/api/site/social-links"));
        Assert.Equal(["Facebook", "Instagram"], publicLinks.EnumerateArray().Select(l => l.GetProperty("platform").GetString()!).ToArray());

        // Hide one, edit another, reorder.
        (await Admin.PutAsJsonAsync("/api/admin/site/social-links/Facebook", new { url = "https://www.facebook.com/hudhudnest", isActive = false, sortOrder = 1 })).EnsureSuccessStatusCode();
        (await Admin.PutAsJsonAsync("/api/admin/site/social-links/YouTube", new { url = "https://www.youtube.com/@hudhudnest2", isActive = true, sortOrder = 0 })).EnsureSuccessStatusCode();
        publicLinks = await Json(await Anonymous.GetAsync("/api/site/social-links"));
        Assert.Equal(["YouTube", "Instagram"], publicLinks.EnumerateArray().Select(l => l.GetProperty("platform").GetString()!).ToArray());

        (await Admin.PutAsJsonAsync("/api/admin/site/social-links/Instagram", new { url = "https://www.instagram.com/hudhudnest", isActive = false, sortOrder = 2 })).EnsureSuccessStatusCode();
        publicLinks = await Json(await Anonymous.GetAsync("/api/site/social-links"));
        Assert.Single(publicLinks.EnumerateArray());
    }

    [Theory]
    [InlineData("Facebook", "http://www.facebook.com/x")]          // not https
    [InlineData("Facebook", "https://evil.example/facebook.com")]  // other domain
    [InlineData("Instagram", "https://facebook.com/x")]            // wrong platform
    [InlineData("TikTok", "https://tiktok.com.evil.example/x")]    // look-alike host
    [InlineData("YouTube", "javascript:alert(1)")]
    [InlineData("YouTube", "https://user:pw@youtube.com/x")]
    [InlineData("YouTube", "")]
    public async Task InvalidAddresses_AreRefused(string platform, string url)
    {
        var response = await Admin.PutAsJsonAsync($"/api/admin/site/social-links/{platform}", new { url, isActive = true, sortOrder = 1 });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Empty((await Json(await Anonymous.GetAsync("/api/site/social-links"))).EnumerateArray());
    }

    [Fact]
    public async Task OnlyAdministrators_CanChangeLinks()
    {
        var user = await Factory.SeedUserAsync("plain");
        var body = new { url = "https://www.facebook.com/x", isActive = true, sortOrder = 1 };
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.PutAsJsonAsync("/api/admin/site/social-links/Facebook", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As(user).PutAsJsonAsync("/api/admin/site/social-links/Facebook", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await As(user).GetAsync("/api/admin/site/social-links")).StatusCode);
    }
}
