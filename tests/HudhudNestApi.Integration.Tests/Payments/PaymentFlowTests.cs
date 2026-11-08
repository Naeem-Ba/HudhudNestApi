using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Integration.Tests.Payments;

/// <summary>The payment engine end to end over real HTTP and Postgres: order → sandbox checkout → signed notification → delivery.</summary>
[Trait("Feature", "Payments")]
public sealed class PaymentFlowTests : PaymentTestHost
{
    private async Task AssertNoPaidPlanAsync()
    {
        var me = await Expect(await PayerClient.GetAsync("/api/users/me"), HttpStatusCode.OK);
        var tier = me.TryGetProperty("planTier", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.String ? t.GetString() : null;
        Assert.True(tier is null or "free" or "Free", $"expected no paid plan, got '{tier}'");
    }

    [Fact(DisplayName = "Happy path: a basic plan is bought, delivered, invoiced and starts a subscription")]
    public async Task PlanPurchase_EndToEnd()
    {
        var catalog = await Expect(await PayerClient.GetAsync("/api/payments/catalog?currency=USD"), HttpStatusCode.OK);
        Assert.True(catalog.GetProperty("enabled").GetBoolean());
        Assert.Contains(catalog.GetProperty("providers").EnumerateArray(), p => p.GetProperty("code").GetString() == "test" && p.GetProperty("isSandbox").GetBoolean());

        var quote = await Expect(await PayerClient.PostAsJsonAsync("/api/payments/quote", new
        {
            productType = "PlanSubscription",
            planTier = "basic",
            interval = "Monthly",
            currencyCode = "USD",
            billingCountry = "DE",
        }), HttpStatusCode.OK);
        Assert.Equal(49m, quote.GetProperty("totalAmount").GetDecimal());

        var order = await CreateOrderAsync(PayerClient, PlanOrder("order-key-0001"));
        var orderId = order.GetProperty("id").GetGuid();
        Assert.Equal("Pending", order.GetProperty("status").GetString());
        Assert.Equal("test", order.GetProperty("providerCode").GetString());
        Assert.Contains("/payments/sandbox/", order.GetProperty("checkoutUrl").GetString());
        Assert.Matches(@"^HN-\d{8}-[A-Z0-9]{8}$", order.GetProperty("orderNumber").GetString()!);

        // Reading the order never pays it, and neither does a return from the checkout page.
        Assert.Equal("Pending", (await GetOrderAsync(PayerClient, orderId)).GetProperty("status").GetString());
        await AssertNoPaidPlanAsync();

        var simulated = await SimulateAsync(PayerClient, orderId, "succeeded");
        Assert.Equal("Accepted", simulated.GetProperty("outcome").GetString());

        var paid = await GetOrderAsync(PayerClient, orderId);
        Assert.Equal("Succeeded", paid.GetProperty("status").GetString());
        Assert.Equal("Granted", paid.GetProperty("entitlementStatus").GetString());

        var me = await Expect(await PayerClient.GetAsync("/api/users/me"), HttpStatusCode.OK);
        Assert.Equal("basic", me.GetProperty("planTier").GetString(), ignoreCase: true);
        Assert.Equal("Active", me.GetProperty("planStatus").GetString());

        var invoices = await Expect(await PayerClient.GetAsync("/api/payments/invoices"), HttpStatusCode.OK);
        Assert.Equal(1, invoices.GetArrayLength());
        Assert.Matches(@"^INV-\d{4}-000001$", invoices[0].GetProperty("number").GetString()!);
        Assert.Equal(49m, invoices[0].GetProperty("grossAmount").GetDecimal());
        Assert.Equal("HudhudNest Test Company", invoices[0].GetProperty("sellerName").GetString());

        var sub = await Expect(await PayerClient.GetAsync("/api/payments/subscription"), HttpStatusCode.OK);
        Assert.Equal("Active", sub.GetProperty("status").GetString());
        Assert.Equal("Monthly", sub.GetProperty("interval").GetString());

        // The audit trail tells the whole story, in order.
        var actions = await Db(db => db.PaymentAuditLogs.AsNoTracking().Where(a => a.OrderId == orderId).OrderBy(a => a.OccurredAt).Select(a => a.Action).ToListAsync());
        Assert.Contains("order.created", actions);
        Assert.Contains("order.succeeded", actions);
        Assert.Contains("entitlement.granted", actions);
    }

    [Fact(DisplayName = "A repeated idempotency key returns the same order; reusing it for different content is refused")]
    public async Task Idempotency()
    {
        var first = await CreateOrderAsync(PayerClient, PlanOrder("same-key-12345"));
        var second = await CreateOrderAsync(PayerClient, PlanOrder("same-key-12345"));
        Assert.Equal(first.GetProperty("id").GetGuid(), second.GetProperty("id").GetGuid());
        Assert.Equal(1, await Db(db => db.PaymentOrders.CountAsync()));

        var conflict = await CreateOrderAsync(PayerClient, PlanOrder("same-key-12345", tier: "premium"), HttpStatusCode.Conflict);
        Assert.Equal("PAYMENT_IDEMPOTENCY_KEY_REUSED", conflict.GetProperty("code").GetString());

        // Another user's identical key is a different order.
        var third = await CreateOrderAsync(OtherClient, PlanOrder("same-key-12345"));
        Assert.NotEqual(first.GetProperty("id").GetGuid(), third.GetProperty("id").GetGuid());

        await Expect(await PayerClient.PostAsJsonAsync("/api/payments/orders", PlanOrder("short")), HttpStatusCode.UnprocessableEntity);
    }

    [Fact(DisplayName = "The price is the server's: amounts, discounts and totals sent by the client are ignored")]
    public async Task ClientCannotChoosePrice()
    {
        var order = await Expect(await PayerClient.PostAsJsonAsync("/api/payments/orders", new
        {
            productType = "PlanSubscription",
            planTier = "premium",
            interval = "Monthly",
            currencyCode = "USD",
            providerCode = "test",
            idempotencyKey = "tamper-key-0001",
            totalAmount = 0.01m,
            unitAmount = 0.01m,
            discountAmount = 98m,
            taxAmount = 0m,
            amount = 0.01m,
        }), HttpStatusCode.OK);
        Assert.Equal(99m, order.GetProperty("totalAmount").GetDecimal());
        Assert.Equal(99m, order.GetProperty("unitAmount").GetDecimal());
    }

    [Fact(DisplayName = "Unknown plans, free plan, unknown provider and unsupported currency are refused before any order exists")]
    public async Task InvalidRequests()
    {
        await Expect(await PayerClient.PostAsJsonAsync("/api/payments/orders", PlanOrder("bad-plan-0001", tier: "nope")), HttpStatusCode.UnprocessableEntity);
        await Expect(await PayerClient.PostAsJsonAsync("/api/payments/orders", PlanOrder("free-plan-001", tier: "free")), HttpStatusCode.UnprocessableEntity);
        await Expect(await PayerClient.PostAsJsonAsync("/api/payments/orders", new
        {
            productType = "PlanSubscription",
            planTier = "basic",
            interval = "Monthly",
            currencyCode = "USD",
            providerCode = "stripe",
            idempotencyKey = "stripe-key-001",
        }), HttpStatusCode.UnprocessableEntity);
        await Expect(await PayerClient.PostAsJsonAsync("/api/payments/orders", PlanOrder("jpy-key-00001", currency: "JPY")), HttpStatusCode.UnprocessableEntity);
        Assert.Equal(0, await Db(db => db.PaymentOrders.CountAsync()));
    }

    [Fact(DisplayName = "A failed payment fails the order and delivers nothing")]
    public async Task FailedPayment()
    {
        var order = await CreateOrderAsync(PayerClient, PlanOrder("fail-key-00001"));
        var id = order.GetProperty("id").GetGuid();

        await SimulateAsync(PayerClient, id, "failed");

        var failed = await GetOrderAsync(PayerClient, id);
        Assert.Equal("Failed", failed.GetProperty("status").GetString());
        Assert.Equal("card_declined", failed.GetProperty("failureCode").GetString());
        await AssertNoPaidPlanAsync();
        Assert.Equal(0, await Db(db => db.PaymentInvoices.CountAsync()));
        Assert.Equal(0, await Db(db => db.PaymentEntitlements.CountAsync()));
    }

    [Fact(DisplayName = "A user can cancel an unpaid order; a paid order can only be refunded")]
    public async Task CancelOrder()
    {
        var order = await CreateOrderAsync(PayerClient, PlanOrder("cancel-key-001"));
        var id = order.GetProperty("id").GetGuid();

        var cancelled = await Expect(await PayerClient.PostAsync($"/api/payments/orders/{id}/cancel", null), HttpStatusCode.OK);
        Assert.Equal("Cancelled", cancelled.GetProperty("status").GetString());

        var paid = await CreateOrderAsync(PayerClient, PlanOrder("cancel-key-002"));
        var paidId = paid.GetProperty("id").GetGuid();
        await SimulateAsync(PayerClient, paidId, "succeeded");
        var refused = await Expect(await PayerClient.PostAsync($"/api/payments/orders/{paidId}/cancel", null), HttpStatusCode.Conflict);
        Assert.Equal("PAYMENT_ORDER_ALREADY_PAID", refused.GetProperty("code").GetString());
    }

    [Fact(DisplayName = "Five simultaneous success notifications settle the order exactly once")]
    public async Task ConcurrentSettlement_IsExactlyOnce()
    {
        var order = await CreateOrderAsync(PayerClient, PlanOrder("race-key-00001"));
        var id = order.GetProperty("id").GetGuid();

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => SimulateAsync(PayerClient, id, "succeeded")));

        Assert.Equal("Succeeded", (await GetOrderAsync(PayerClient, id)).GetProperty("status").GetString());
        Assert.Equal(1, await Db(db => db.PaymentInvoices.CountAsync()));
        Assert.Equal(1, await Db(db => db.PaymentOutbox.CountAsync()));
        Assert.Equal(1, await Db(db => db.PaymentEntitlements.CountAsync(e => e.Status == EntitlementStatus.Granted)));
        Assert.Equal(1, await Db(db => db.PaymentSubscriptions.CountAsync()));
        Assert.Equal(1, await Db(db => db.PaymentAuditLogs.CountAsync(a => a.Action == "order.succeeded")));
    }

    [Fact(DisplayName = "Cancelling a subscription keeps the paid benefits until the period ends, and can be undone")]
    public async Task CancelAndResumeSubscription()
    {
        var order = await CreateOrderAsync(PayerClient, PlanOrder("sub-key-000001", autoRenew: true));
        await SimulateAsync(PayerClient, order.GetProperty("id").GetGuid(), "succeeded");

        var before = await Expect(await PayerClient.GetAsync("/api/payments/subscription"), HttpStatusCode.OK);
        Assert.True(before.GetProperty("autoRenew").GetBoolean());
        Assert.Equal("Authorized", before.GetProperty("renewalAuthorization").GetString());
        Assert.Equal(49m, before.GetProperty("consentAmount").GetDecimal());

        var cancelled = await Expect(await PayerClient.PostAsync("/api/payments/subscription/cancel", null), HttpStatusCode.OK);
        Assert.True(cancelled.GetProperty("cancelAtPeriodEnd").GetBoolean());
        Assert.False(cancelled.GetProperty("autoRenew").GetBoolean());
        Assert.Equal("basic", (await Expect(await PayerClient.GetAsync("/api/users/me"), HttpStatusCode.OK)).GetProperty("planTier").GetString(), ignoreCase: true);

        var resumed = await Expect(await PayerClient.PostAsync("/api/payments/subscription/resume", null), HttpStatusCode.OK);
        Assert.False(resumed.GetProperty("cancelAtPeriodEnd").GetBoolean());
    }

    [Fact(DisplayName = "A second paid plan order for the same tier extends instead of opening a second subscription")]
    public async Task OneLiveSubscriptionPerUser()
    {
        var first = await CreateOrderAsync(PayerClient, PlanOrder("one-sub-0000001"));
        await SimulateAsync(PayerClient, first.GetProperty("id").GetGuid(), "succeeded");
        var second = await CreateOrderAsync(PayerClient, PlanOrder("one-sub-0000002"));
        await SimulateAsync(PayerClient, second.GetProperty("id").GetGuid(), "succeeded");

        Assert.Equal(1, await Db(db => db.PaymentSubscriptions.CountAsync()));
        Assert.Equal(2, await Db(db => db.PaymentInvoices.CountAsync()));
        var numbers = await Db(db => db.PaymentInvoices.AsNoTracking().OrderBy(i => i.Number).Select(i => i.Number).ToListAsync());
        Assert.EndsWith("000001", numbers[0]);
        Assert.EndsWith("000002", numbers[1]); // consecutive, no gap
    }
}
