using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Leads;
using HudhudNestApi.Infrastructure.Leads;

namespace HudhudNestApi.Infrastructure.Tests.Leads;

/// <summary>
/// The human check of the public lead form, with a fake Cloudflare: what is accepted, what is refused, and that nothing is
/// asked of Cloudflare when no key is configured.
/// </summary>
public sealed class TurnstileLeadChallengeVerifierTests
{
    private sealed class FakeCloudflare(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? LastRequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            LastRequestBody = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class Outage : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => throw new HttpRequestException("down");
    }

    private static TurnstileLeadChallengeVerifier Make(HttpMessageHandler handler, Action<LeadOptions>? configure = null)
    {
        var options = new LeadOptions { TurnstileSiteKey = "site", TurnstileSecretKey = "secret" };
        configure?.Invoke(options);
        return new TurnstileLeadChallengeVerifier(new HttpClient(handler), Options.Create(options), NullLogger<TurnstileLeadChallengeVerifier>.Instance);
    }

    [Fact]
    public async Task Without_keys_it_is_off_and_never_calls_Cloudflare()
    {
        var cloudflare = new FakeCloudflare(HttpStatusCode.OK, "{}");
        var verifier = Make(cloudflare, o => { o.TurnstileSecretKey = null; });

        Assert.False(verifier.IsConfigured);
        Assert.True(await verifier.VerifyAsync(null, "1.2.3.4"));
        Assert.Equal(0, cloudflare.Calls);

        var onlySiteKey = Make(cloudflare, o => { o.TurnstileSecretKey = ""; });
        Assert.False(onlySiteKey.IsConfigured);
    }

    [Fact]
    public async Task A_valid_token_for_this_form_passes_and_the_secret_goes_only_to_Cloudflare()
    {
        var cloudflare = new FakeCloudflare(HttpStatusCode.OK, """{"success":true,"hostname":"hudhudnest.com","action":"public-lead"}""");
        var verifier = Make(cloudflare);

        Assert.True(verifier.IsConfigured);
        Assert.Equal("site", verifier.SiteKey);
        Assert.True(await verifier.VerifyAsync("token-1", "1.2.3.4"));
        Assert.Contains("secret=secret", cloudflare.LastRequestBody);
        Assert.Contains("response=token-1", cloudflare.LastRequestBody);
        Assert.Contains("remoteip=1.2.3.4", cloudflare.LastRequestBody);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_missing_token_is_refused_without_asking_Cloudflare(string? token)
    {
        var cloudflare = new FakeCloudflare(HttpStatusCode.OK, """{"success":true,"action":"public-lead"}""");
        Assert.False(await Make(cloudflare).VerifyAsync(token, "1.2.3.4"));
        Assert.Equal(0, cloudflare.Calls);
    }

    [Fact]
    public async Task An_oversized_token_is_refused_without_asking_Cloudflare()
    {
        var cloudflare = new FakeCloudflare(HttpStatusCode.OK, """{"success":true,"action":"public-lead"}""");
        Assert.False(await Make(cloudflare).VerifyAsync(new string('a', 2049), "1.2.3.4"));
        Assert.Equal(0, cloudflare.Calls);
    }

    [Fact]
    public async Task A_failed_or_reused_token_is_refused()
    {
        // Cloudflare answers success=false for an expired, invalid or already used token ("timeout-or-duplicate").
        var reused = new FakeCloudflare(HttpStatusCode.OK, """{"success":false,"error-codes":["timeout-or-duplicate"]}""");
        Assert.False(await Make(reused).VerifyAsync("used", "1.2.3.4"));

        var serverError = new FakeCloudflare(HttpStatusCode.InternalServerError, "{}");
        Assert.False(await Make(serverError).VerifyAsync("t", "1.2.3.4"));

        var garbage = new FakeCloudflare(HttpStatusCode.OK, "not json");
        Assert.False(await Make(garbage).VerifyAsync("t", "1.2.3.4"));
    }

    [Fact]
    public async Task A_token_solved_for_another_action_is_refused()
    {
        var other = new FakeCloudflare(HttpStatusCode.OK, """{"success":true,"hostname":"hudhudnest.com","action":"login"}""");
        Assert.False(await Make(other).VerifyAsync("t", "1.2.3.4"));

        var none = new FakeCloudflare(HttpStatusCode.OK, """{"success":true,"hostname":"hudhudnest.com"}""");
        Assert.False(await Make(none).VerifyAsync("t", "1.2.3.4"));
    }

    [Fact]
    public async Task The_hostname_is_checked_only_when_a_list_is_configured()
    {
        const string elsewhere = """{"success":true,"hostname":"evil.example","action":"public-lead"}""";
        Assert.True(await Make(new FakeCloudflare(HttpStatusCode.OK, elsewhere)).VerifyAsync("t", null));

        Action<LeadOptions> restrict = o => o.TurnstileAllowedHostnames = ["hudhudnest.com", "www.hudhudnest.com"];
        Assert.False(await Make(new FakeCloudflare(HttpStatusCode.OK, elsewhere), restrict).VerifyAsync("t", null));
        Assert.True(await Make(new FakeCloudflare(HttpStatusCode.OK,
            """{"success":true,"hostname":"WWW.HudhudNest.com","action":"public-lead"}"""), restrict).VerifyAsync("t", null));
        Assert.False(await Make(new FakeCloudflare(HttpStatusCode.OK, """{"success":true,"action":"public-lead"}"""), restrict).VerifyAsync("t", null));
    }

    [Fact]
    public async Task A_Cloudflare_outage_fails_closed_for_the_challenged_request()
    {
        Assert.False(await Make(new Outage()).VerifyAsync("t", "1.2.3.4"));
    }
}
