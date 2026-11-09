using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Users.Constants;
using HudhudNestApi.Infrastructure.Persistence;
using HudhudNestApi.Infrastructure.Persistence.Seeds;
using HudhudNestApi.Integration.Tests.Investments;

namespace HudhudNestApi.Integration.Tests.Payments;

/// <summary>Shared setup for the payment tests: payments switched on with the sandbox provider, real Postgres, real tokens.</summary>
public abstract class PaymentTestHost : IAsyncLifetime
{
    protected const string WebhookSecret = "integration-test-webhook-secret";

    protected readonly InvestmentApiTestFactory Factory;
    protected SeededUser Payer = null!;
    protected SeededUser Other = null!;
    protected SeededUser Admin = null!;

    protected PaymentTestHost(bool paymentsEnabled = true)
    {
        Factory = new InvestmentApiTestFactory(paymentsEnabled
            ? new Dictionary<string, string?>
            {
                ["Payments:Enabled"] = "true",
                ["Payments:AllowTestProvider"] = "true",
                ["Payments:ReturnBaseUrl"] = "https://app.test",
                ["Payments:Seller:Name"] = "HudhudNest Test Company",
                ["Payments:Seller:Address"] = "Test Street 1, Damascus",
                ["Payments:Seller:Country"] = "SY",
                ["Payments:Providers:test:WebhookSecret"] = WebhookSecret,
            }
            : null);
    }

    protected HttpClient PayerClient => Factory.AuthedClient(Payer.AccessToken);
    protected HttpClient OtherClient => Factory.AuthedClient(Other.AccessToken);
    protected HttpClient AdminClient => Factory.AuthedClient(Admin.AccessToken);
    protected HttpClient Anonymous => Factory.CreateClient();

    public virtual async Task InitializeAsync()
    {
        await Factory.PrepareDatabaseAsync();
        await Factory.InScopeAsync(services => DatabaseSeeder.SeedAsync(services));
        await RefreshLookupsAsync();
        Assert.True(await Db(db => db.Currencies.CountAsync()) >= 3, "currencies were not seeded");
        Assert.True(await Db(db => db.Plans.CountAsync()) >= 3, "plans were not seeded");
        Payer = await Factory.SeedUserAsync("payer");
        Other = await Factory.SeedUserAsync("other");
        Admin = await Factory.SeedUserAsync("pay-admin", RoleNames.Admin);
    }

    public virtual async Task DisposeAsync()
    {
        await RefreshLookupsAsync();
        Factory.Dispose();
    }

    private Task RefreshLookupsAsync() => Factory.InScopeAsync(
        services => services.GetRequiredService<ICommonLookupService>().RefreshAllAsync());

    protected static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return string.IsNullOrWhiteSpace(text) ? default : JsonDocument.Parse(text).RootElement.Clone();
    }

    protected static async Task<JsonElement> Expect(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"expected {(int)expected}, got {(int)response.StatusCode}: {body}");
        return string.IsNullOrWhiteSpace(body) ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    protected static object PlanOrder(string key, string tier = "basic", string interval = "Monthly", bool autoRenew = false, string currency = "USD") => new
    {
        productType = "PlanSubscription",
        planTier = tier,
        interval,
        currencyCode = currency,
        providerCode = "test",
        billingCountry = "DE",
        idempotencyKey = key,
        renewalConsent = autoRenew ? new { accepted = true, termsVersion = "2026-11-08" } : null,
    };

    protected async Task<JsonElement> CreateOrderAsync(HttpClient client, object body, HttpStatusCode expected = HttpStatusCode.OK)
        => await Expect(await client.PostAsJsonAsync("/api/payments/orders", body), expected);

    protected async Task<JsonElement> SimulateAsync(HttpClient client, Guid orderId, string outcome, HttpStatusCode expected = HttpStatusCode.OK)
        => await Expect(await client.PostAsJsonAsync($"/api/payments/sandbox/orders/{orderId}/simulate", new { outcome }), expected);

    protected async Task<JsonElement> GetOrderAsync(HttpClient client, Guid orderId)
        => await Expect(await client.GetAsync($"/api/payments/orders/{orderId}"), HttpStatusCode.OK);

    /// <summary>Signs a body exactly as the sandbox provider's server would (HMAC-SHA256 over "t.body").</summary>
    protected static (string Body, string Signature) Sign(object payload, DateTime? at = null, string? secret = null)
    {
        var body = JsonSerializer.Serialize(payload, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var t = new DateTimeOffset(at ?? DateTime.UtcNow, TimeSpan.Zero).ToUnixTimeSeconds();
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret ?? WebhookSecret), Encoding.UTF8.GetBytes($"{t}.{body}"));
        return (body, $"t={t},v1={Convert.ToHexString(mac).ToLowerInvariant()}");
    }

    protected static HttpRequestMessage Webhook(string provider, string body, string? signature)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/payments/webhooks/{provider}")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        if (signature is not null) request.Headers.Add("X-Test-Signature", signature);
        return request;
    }

    protected static object SucceededEvent(string eventId, string reference, Guid orderId, decimal amount, string currency = "USD") => new
    {
        id = eventId,
        type = "payment.succeeded",
        reference,
        paymentId = "pay_" + orderId.ToString("N")[..8],
        orderId,
        amount,
        currency,
        occurredAt = DateTime.UtcNow,
    };

    protected Task<T> Db<T>(Func<AppDbContext, Task<T>> action) => Factory.InScopeAsync(async services =>
        await action(services.GetRequiredService<AppDbContext>()));

    protected Task<string> ReferenceOfAsync(Guid orderId) => Db(db => db.PaymentTransactions.AsNoTracking()
        .Where(t => t.OrderId == orderId).Select(t => t.ProviderReference).SingleAsync());
}
