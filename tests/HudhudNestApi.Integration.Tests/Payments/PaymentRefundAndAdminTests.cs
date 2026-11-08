using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Integration.Tests.Payments;

/// <summary>Refunds (customer request, administrator decision, provider answer, credit note, taking the benefit back) and the back office views.</summary>
[Trait("Feature", "Payments")]
public sealed class PaymentRefundAndAdminTests : PaymentTestHost
{
    private async Task<Guid> PaidPlanOrderAsync(string key = "paid-key-000001")
    {
        var order = await CreateOrderAsync(PayerClient, PlanOrder(key));
        var id = order.GetProperty("id").GetGuid();
        await SimulateAsync(PayerClient, id, "succeeded");
        return id;
    }

    private async Task<string?> PlanTierAsync()
    {
        var me = await Expect(await PayerClient.GetAsync("/api/users/me"), HttpStatusCode.OK);
        return me.TryGetProperty("planTier", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.String ? t.GetString()?.ToLowerInvariant() : null;
    }

    [Fact(DisplayName = "Customer refund request → administrator approves → provider confirms → credit note, plan taken back, order Refunded")]
    public async Task RefundLifecycle()
    {
        var orderId = await PaidPlanOrderAsync();
        Assert.Equal("basic", await PlanTierAsync());

        var requested = await Expect(await PayerClient.PostAsJsonAsync($"/api/payments/orders/{orderId}/refund-request", new { reason = "Changed my mind" }), HttpStatusCode.OK);
        Assert.Equal("Requested", requested.GetProperty("status").GetString());
        Assert.Equal(49m, requested.GetProperty("amount").GetDecimal());
        var refundId = requested.GetProperty("id").GetGuid();

        // Asking twice does not open a second refund.
        var again = await Expect(await PayerClient.PostAsJsonAsync($"/api/payments/orders/{orderId}/refund-request", new { reason = "again" }), HttpStatusCode.Conflict);
        Assert.Equal("REFUND_ALREADY_OPEN", again.GetProperty("code").GetString());

        // Nothing has moved yet: a request is not a refund.
        Assert.Equal("Succeeded", (await GetOrderAsync(PayerClient, orderId)).GetProperty("status").GetString());
        Assert.Equal("basic", await PlanTierAsync());

        var approved = await Expect(await AdminClient.PostAsJsonAsync($"/api/admin/payments/refunds/{refundId}/approve", new { note = "ok" }), HttpStatusCode.OK);
        Assert.Equal("Succeeded", approved.GetProperty("status").GetString());

        var order = await GetOrderAsync(PayerClient, orderId);
        Assert.Equal("Refunded", order.GetProperty("status").GetString());
        Assert.Equal(49m, order.GetProperty("refundedAmount").GetDecimal());

        var invoices = await Expect(await PayerClient.GetAsync("/api/payments/invoices"), HttpStatusCode.OK);
        Assert.Equal(2, invoices.GetArrayLength());
        Assert.Contains(invoices.EnumerateArray(), i => i.GetProperty("kind").GetString() == "CreditNote" && i.GetProperty("number").GetString()!.StartsWith("CN-"));

        // The benefit that was paid for is taken back with the money: the plan's end date moves to now, so it reads as Expired.
        var me = await Expect(await PayerClient.GetAsync("/api/users/me"), HttpStatusCode.OK);
        Assert.Equal("Expired", me.GetProperty("planStatus").GetString());

        var mine = await Expect(await PayerClient.GetAsync("/api/payments/refunds"), HttpStatusCode.OK);
        Assert.Equal(1, mine.GetArrayLength());

        // A decided refund cannot be decided again.
        var twice = await Expect(await AdminClient.PostAsJsonAsync($"/api/admin/payments/refunds/{refundId}/approve", new { note = "again" }), HttpStatusCode.Conflict);
        Assert.Equal("REFUND_ALREADY_DECIDED", twice.GetProperty("code").GetString());
    }

    [Fact(DisplayName = "A rejected refund leaves the money and the benefit where they were")]
    public async Task RefundRejected()
    {
        var orderId = await PaidPlanOrderAsync();
        var refund = await Expect(await PayerClient.PostAsJsonAsync($"/api/payments/orders/{orderId}/refund-request", new { reason = "no" }), HttpStatusCode.OK);
        var rejected = await Expect(await AdminClient.PostAsJsonAsync($"/api/admin/payments/refunds/{refund.GetProperty("id").GetGuid()}/reject", new { note = "policy" }), HttpStatusCode.OK);
        Assert.Equal("Rejected", rejected.GetProperty("status").GetString());
        Assert.Equal("Succeeded", (await GetOrderAsync(PayerClient, orderId)).GetProperty("status").GetString());
        Assert.Equal("basic", await PlanTierAsync());
    }

    [Fact(DisplayName = "Refund rules: unpaid order, empty reason, closed window and over-refunding are all refused")]
    public async Task RefundRules()
    {
        var unpaid = await CreateOrderAsync(PayerClient, PlanOrder("unpaid-key-0001"));
        var unpaidId = unpaid.GetProperty("id").GetGuid();
        var notRefundable = await Expect(await PayerClient.PostAsJsonAsync($"/api/payments/orders/{unpaidId}/refund-request", new { reason = "x" }), HttpStatusCode.Conflict);
        Assert.Equal("REFUND_ORDER_NOT_REFUNDABLE", notRefundable.GetProperty("code").GetString());

        var paidId = await PaidPlanOrderAsync("paid-key-000002");
        await Expect(await PayerClient.PostAsJsonAsync($"/api/payments/orders/{paidId}/refund-request", new { reason = "  " }), HttpStatusCode.UnprocessableEntity);

        // Administrator: more than was paid.
        await Expect(await AdminClient.PostAsJsonAsync($"/api/admin/payments/orders/{paidId}/refunds", new { amount = 49.01m, reason = "too much" }), HttpStatusCode.UnprocessableEntity);
        await Expect(await AdminClient.PostAsJsonAsync($"/api/admin/payments/orders/{paidId}/refunds", new { amount = 0m, reason = "zero" }), HttpStatusCode.UnprocessableEntity);

        // The window: a purchase older than the configured days cannot be refunded by the customer.
        await Db(db => db.Database.ExecuteSqlAsync($"UPDATE \"PaymentOrders\" SET \"PaidAt\" = now() - interval '40 days' WHERE \"Id\" = {paidId}"));
        var closed = await Expect(await PayerClient.PostAsJsonAsync($"/api/payments/orders/{paidId}/refund-request", new { reason = "late" }), HttpStatusCode.Conflict);
        Assert.Equal("REFUND_WINDOW_CLOSED", closed.GetProperty("code").GetString());
    }

    [Fact(DisplayName = "Partial refunds add up and can never exceed the amount paid")]
    public async Task PartialRefunds_NeverExceedTotal()
    {
        var orderId = await PaidPlanOrderAsync();
        var first = await Expect(await AdminClient.PostAsJsonAsync($"/api/admin/payments/orders/{orderId}/refunds", new { amount = 20m, reason = "goodwill" }), HttpStatusCode.OK);
        Assert.Equal("Succeeded", first.GetProperty("status").GetString());
        Assert.Equal("PartiallyRefunded", (await GetOrderAsync(PayerClient, orderId)).GetProperty("status").GetString());

        await Expect(await AdminClient.PostAsJsonAsync($"/api/admin/payments/orders/{orderId}/refunds", new { amount = 30m, reason = "too much" }), HttpStatusCode.UnprocessableEntity);
        var rest = await Expect(await AdminClient.PostAsJsonAsync($"/api/admin/payments/orders/{orderId}/refunds", new { reason = "rest" }), HttpStatusCode.OK);
        Assert.Equal(29m, rest.GetProperty("amount").GetDecimal());

        var order = await GetOrderAsync(PayerClient, orderId);
        Assert.Equal("Refunded", order.GetProperty("status").GetString());
        Assert.Equal(49m, order.GetProperty("refundedAmount").GetDecimal());
        Assert.Equal(2, await Db(db => db.PaymentInvoices.CountAsync(i => i.Kind == PaymentInvoiceKind.CreditNote)));
    }

    // ── back office views ──────────────────────────────────────────────────────────────────────
    [Fact(DisplayName = "Dashboard, order list, order detail, subscriptions, refunds, audit and reports tell the same story")]
    public async Task BackOffice_Views()
    {
        var orderId = await PaidPlanOrderAsync();
        var open = await CreateOrderAsync(OtherClient, PlanOrder("open-key-000001", tier: "premium"));
        var openId = open.GetProperty("id").GetGuid();

        var dashboard = await Expect(await AdminClient.GetAsync("/api/admin/payments/dashboard"), HttpStatusCode.OK);
        Assert.Equal(2, dashboard.GetProperty("totalOrders").GetInt32());
        Assert.Equal(1, dashboard.GetProperty("succeeded").GetInt32());
        Assert.Equal(1, dashboard.GetProperty("pending").GetInt32());
        Assert.Equal(1, dashboard.GetProperty("activeSubscriptions").GetInt32());
        var usd = dashboard.GetProperty("revenueByCurrency").EnumerateArray().Single(c => c.GetProperty("currencyCode").GetString() == "USD");
        Assert.Equal(49m, usd.GetProperty("amount").GetDecimal());

        var list = await Expect(await AdminClient.GetAsync("/api/admin/payments/orders?status=Succeeded"), HttpStatusCode.OK);
        Assert.Equal(1, list.GetProperty("total").GetInt32());
        Assert.Equal(orderId, list.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.True(list.GetProperty("items")[0].GetProperty("isSandbox").GetBoolean());

        var bySearch = await Expect(await AdminClient.GetAsync($"/api/admin/payments/orders?search={Uri.EscapeDataString(list.GetProperty("items")[0].GetProperty("orderNumber").GetString()![..12])}"), HttpStatusCode.OK);
        Assert.True(bySearch.GetProperty("total").GetInt32() >= 1);

        var detail = await Expect(await AdminClient.GetAsync($"/api/admin/payments/orders/{orderId}"), HttpStatusCode.OK);
        Assert.Equal(Payer.Id, detail.GetProperty("userId").GetGuid());
        Assert.True(detail.GetProperty("transactions").GetArrayLength() >= 1);
        Assert.True(detail.GetProperty("audit").GetArrayLength() >= 3);
        Assert.True(detail.GetProperty("webhooks").GetArrayLength() >= 1);

        var subs = await Expect(await AdminClient.GetAsync("/api/admin/payments/subscriptions?status=Active"), HttpStatusCode.OK);
        Assert.Equal(1, subs.GetProperty("total").GetInt32());

        var report = await Expect(await AdminClient.GetAsync("/api/admin/payments/reports?groupBy=product"), HttpStatusCode.OK);
        Assert.Contains(report.GetProperty("rows").EnumerateArray(), r => r.GetProperty("key").GetString() == "PlanSubscription" && r.GetProperty("succeeded").GetInt32() == 1);

        var audit = await Expect(await AdminClient.GetAsync($"/api/admin/payments/audit?orderId={orderId}"), HttpStatusCode.OK);
        Assert.True(audit.GetProperty("total").GetInt32() >= 3);

        // An admin note is audited, and the other user's open order is still unpaid.
        await Expect(await AdminClient.PostAsJsonAsync($"/api/admin/payments/orders/{openId}/notes", new { note = "Customer called, still deciding." }), HttpStatusCode.NoContent);
        Assert.Equal(1, await Db(db => db.PaymentAuditLogs.CountAsync(a => a.Action == "order.manual_review_note" && a.ActorUserId == Admin.Id)));
        Assert.Equal("Pending", (await GetOrderAsync(OtherClient, openId)).GetProperty("status").GetString());
    }

    [Fact(DisplayName = "Providers: the sandbox can be configured; an unimplemented real provider cannot be enabled; changes are audited")]
    public async Task ProviderConfiguration()
    {
        var refused = await Expect(await AdminClient.PutAsJsonAsync("/api/admin/payments/providers/stripe", new { isEnabled = true, businessApprovalNote = "approved by owner" }), HttpStatusCode.Conflict);
        Assert.Contains("not implemented", refused.GetProperty("message").GetString());

        await Expect(await AdminClient.PutAsJsonAsync("/api/admin/payments/providers/unknown", new { isEnabled = true }), HttpStatusCode.NotFound);

        var configured = await Expect(await AdminClient.PutAsJsonAsync("/api/admin/payments/providers/test", new { isEnabled = true, currencies = new[] { "USD" }, countries = new[] { "DE" } }), HttpStatusCode.OK);
        Assert.True(configured.GetProperty("isEnabled").GetBoolean());
        Assert.Equal(1, await Db(db => db.PaymentAuditLogs.CountAsync(a => a.Action == "provider.configured")));

        // The sandbox is now limited to USD: an EUR order cannot use it.
        await Expect(await PayerClient.PostAsJsonAsync("/api/payments/orders", PlanOrder("eur-key-000001", currency: "EUR")), HttpStatusCode.UnprocessableEntity);
    }

    [Fact(DisplayName = "The webhook monitor shows state without payloads; re-running an event that already took effect is refused")]
    public async Task WebhookReprocess_IsHarmless()
    {
        var orderId = await PaidPlanOrderAsync();
        var eventId = await Db(db => db.PaymentWebhookEvents.Select(e => e.Id).SingleAsync());

        var list = await Expect(await AdminClient.GetAsync("/api/admin/payments/webhooks"), HttpStatusCode.OK);
        Assert.Equal(1, list.GetProperty("total").GetInt32());
        Assert.False(list.GetProperty("items")[0].TryGetProperty("payload", out _)); // the monitor shows state, never provider bodies

        // An event that already took effect is not run again: the answer is a clear 409 and nothing changes.
        var refused = await Expect(await AdminClient.PostAsync($"/api/admin/payments/webhooks/{eventId}/reprocess", null), HttpStatusCode.Conflict);
        Assert.Equal("WEBHOOK_ALREADY_PROCESSED", refused.GetProperty("code").GetString());
        Assert.Equal(1, await Db(db => db.PaymentInvoices.CountAsync()));
        Assert.Equal("Succeeded", (await GetOrderAsync(PayerClient, orderId)).GetProperty("status").GetString());
    }
}
