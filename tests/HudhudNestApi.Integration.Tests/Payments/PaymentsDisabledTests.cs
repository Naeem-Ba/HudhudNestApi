using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;

namespace HudhudNestApi.Integration.Tests.Payments;

/// <summary>Payments ship OFF. With the default configuration nothing can be bought, no provider is offered and nothing is stored.</summary>
[Trait("Feature", "Payments")]
public sealed class PaymentsDisabledTests : PaymentTestHost
{
    public PaymentsDisabledTests() : base(paymentsEnabled: false)
    {
    }

    [Fact(DisplayName = "By default the catalog is empty and every purchase answers 503 PAYMENTS_DISABLED")]
    public async Task DisabledByDefault()
    {
        var catalog = await Expect(await PayerClient.GetAsync("/api/payments/catalog"), HttpStatusCode.OK);
        Assert.False(catalog.GetProperty("enabled").GetBoolean());
        Assert.Equal(0, catalog.GetProperty("providers").GetArrayLength());

        var quote = await Expect(await PayerClient.PostAsJsonAsync("/api/payments/quote", new { productType = "PlanSubscription", planTier = "basic", interval = "Monthly", currencyCode = "USD" }), HttpStatusCode.ServiceUnavailable);
        Assert.Equal("PAYMENTS_DISABLED", quote.GetProperty("code").GetString());

        var order = await CreateOrderAsync(PayerClient, PlanOrder("disabled-key-01"), HttpStatusCode.ServiceUnavailable);
        Assert.Equal("PAYMENTS_DISABLED", order.GetProperty("code").GetString());
        Assert.Equal(0, await Db(db => db.PaymentOrders.CountAsync()));
    }

    [Fact(DisplayName = "The admin overview shows the sandbox provider as disabled and the real adapters as not implemented")]
    public async Task ProviderOverview_WhenDisabled()
    {
        var providers = await Expect(await AdminClient.GetAsync("/api/admin/payments/providers"), HttpStatusCode.OK);
        var byCode = providers.EnumerateArray().ToDictionary(p => p.GetProperty("code").GetString()!);
        Assert.False(byCode["test"].GetProperty("isEnabled").GetBoolean());
        foreach (var code in new[] { "stripe", "mollie", "paytabs", "ecash" })
        {
            Assert.False(byCode[code].GetProperty("isImplemented").GetBoolean());
            Assert.False(byCode[code].GetProperty("isEnabled").GetBoolean());
        }
    }
}
