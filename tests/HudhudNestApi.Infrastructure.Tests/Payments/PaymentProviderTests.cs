using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using HudhudNestApi.Application.Payments.Providers;
using HudhudNestApi.Infrastructure.Payments.Providers;

namespace HudhudNestApi.Infrastructure.Tests.Payments;

[Trait("Feature", "Payments")]
public sealed class PaymentProviderTests
{
    private sealed class Env(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "t";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private const string Secret = "unit-test-secret";
    private static TestPaymentProvider Provider()
        => new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Payments:Providers:test:WebhookSecret"] = Secret }).Build());

    private static string Sign(long t, string body)
        => $"t={t},v1={Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes($"{t}.{body}"))).ToLowerInvariant()}";

    private static readonly DateTime Now = new(2026, 11, 8, 12, 0, 0, DateTimeKind.Utc);
    private static long Ts(DateTime d) => new DateTimeOffset(d).ToUnixTimeSeconds();
    private const string Body = "{\"id\":\"evt_1\",\"type\":\"payment.succeeded\",\"reference\":\"r\",\"amount\":10,\"currency\":\"USD\"}";

    private static WebhookRequest Req(string body, string? header, DateTime at)
        => new(body, header is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [TestPaymentProvider.SignatureHeader] = header }, at);

    [Fact(DisplayName = "The sandbox provider is refused in Production and available elsewhere")]
    public void Sandbox_RefusedInProduction()
    {
        var prod = new PaymentProviderRegistry([Provider()], new Env("Production"));
        var dev = new PaymentProviderRegistry([Provider()], new Env("Development"));
        Assert.Null(prod.Find("test"));
        Assert.False(prod.IsAllowedHere(prod.All[0]));
        Assert.NotNull(dev.Find("test"));
        Assert.Null(dev.Find("   "));
    }

    [Fact(DisplayName = "A correctly signed event is accepted and parsed")]
    public async Task Valid_Signature()
    {
        var result = await Provider().VerifyWebhookAsync(Req(Body, Sign(Ts(Now), Body), Now));
        Assert.True(result.IsValid);
        Assert.Equal(PaymentEventKind.PaymentSucceeded, result.Event!.Kind);
    }

    [Fact(DisplayName = "Missing, malformed, forged or tampered signatures are rejected")]
    public async Task Bad_Signatures()
    {
        var p = Provider();
        Assert.Equal("missing_signature", (await p.VerifyWebhookAsync(Req(Body, null, Now))).Reason);
        Assert.Equal("malformed_signature", (await p.VerifyWebhookAsync(Req(Body, "garbage", Now))).Reason);
        Assert.Equal("bad_signature", (await p.VerifyWebhookAsync(Req(Body, $"t={Ts(Now)},v1={new string('a', 64)}", Now))).Reason);
        Assert.Equal("bad_signature", (await p.VerifyWebhookAsync(Req(Body.Replace("10", "1"), Sign(Ts(Now), Body), Now))).Reason);
    }

    [Fact(DisplayName = "A validly signed but old event is refused (anti-replay)")]
    public async Task Old_Event_Refused()
    {
        var header = Sign(Ts(Now.AddMinutes(-6)), Body);
        Assert.Equal("timestamp_out_of_tolerance", (await Provider().VerifyWebhookAsync(Req(Body, header, Now))).Reason);
    }

    [Fact(DisplayName = "Without a configured secret the provider uses a random one nobody outside can know")]
    public async Task NoSecret_Random()
    {
        var p = new TestPaymentProvider(new ConfigurationBuilder().Build());
        Assert.False((await p.VerifyWebhookAsync(Req(Body, Sign(Ts(Now), Body), Now))).IsValid);
    }
}
