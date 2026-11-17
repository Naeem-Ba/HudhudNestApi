using System.Text.Json;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Integration.Tests.Payments;

/// <summary>
/// What an attacker or a curious user can try, and must fail at: forged / replayed / tampered notifications, other
/// people's orders, price manipulation, the back office without the role, and any route that would mark money received by hand.
/// </summary>
[Trait("Feature", "Payments")]
public sealed class PaymentSecurityTests : PaymentTestHost
{
    private async Task<(Guid OrderId, string Reference)> PendingOrderAsync(string key = "sec-key-000001")
    {
        var order = await CreateOrderAsync(PayerClient, PlanOrder(key));
        var id = order.GetProperty("id").GetGuid();
        return (id, await ReferenceOfAsync(id));
    }

    private async Task AssertOrderStatusAsync(Guid orderId, string expected)
        => Assert.Equal(expected, (await GetOrderAsync(PayerClient, orderId)).GetProperty("status").GetString());

    // ── forged notifications ───────────────────────────────────────────────────────────────────
    [Fact(DisplayName = "Webhooks with a missing, wrong, malformed or stale signature are refused and store nothing")]
    public async Task InvalidSignatures_AreRejected()
    {
        var (orderId, reference) = await PendingOrderAsync();
        var payload = SucceededEvent("evt_forged_0001", reference, orderId, 49m);
        var (body, goodSignature) = Sign(payload);

        var wrongSecret = Sign(payload, secret: "not-the-real-secret").Signature;
        var stale = Sign(payload, at: DateTime.UtcNow.AddMinutes(-30)).Signature;
        var future = Sign(payload, at: DateTime.UtcNow.AddMinutes(30)).Signature;
        var tamperedBody = body.Replace("49", "1");

        var attempts = new (string Name, string Body, string? Signature)[]
        {
            ("missing signature", body, null),
            ("wrong secret", body, wrongSecret),
            ("malformed header", body, "garbage"),
            ("empty value", body, "t=,v1="),
            ("not hex", body, "t=1,v1=zzzz"),
            ("stale timestamp (replay of an old capture)", body, stale),
            ("timestamp from the future", body, future),
            ("valid signature for a different body", tamperedBody, goodSignature),
        };

        foreach (var (name, attemptBody, signature) in attempts)
        {
            var response = await Anonymous.SendAsync(Webhook("test", attemptBody, signature));
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{name}: expected 400, got {(int)response.StatusCode}");
        }

        Assert.Equal(0, await Db(db => db.PaymentWebhookEvents.CountAsync()));
        await AssertOrderStatusAsync(orderId, "Pending");
        Assert.Equal(0, await Db(db => db.PaymentInvoices.CountAsync()));
    }

    [Fact(DisplayName = "A correctly signed notification needs no login, settles the order and is idempotent when replayed")]
    public async Task SignedWebhook_SettlesOnce_AndReplayIsHarmless()
    {
        var (orderId, reference) = await PendingOrderAsync();
        var (body, signature) = Sign(SucceededEvent("evt_real_0001", reference, orderId, 49m));

        var first = await Anonymous.SendAsync(Webhook("test", body, signature));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await AssertOrderStatusAsync(orderId, "Succeeded");

        // The provider retries the very same delivery (same body, same signature) several times.
        for (var i = 0; i < 3; i++)
            Assert.Equal(HttpStatusCode.OK, (await Anonymous.SendAsync(Webhook("test", body, signature))).StatusCode);

        Assert.Equal(1, await Db(db => db.PaymentWebhookEvents.CountAsync()));
        Assert.Equal(1, await Db(db => db.PaymentInvoices.CountAsync()));
        Assert.Equal(1, await Db(db => db.PaymentOutbox.CountAsync()));
        Assert.Equal(1, await Db(db => db.PaymentAuditLogs.CountAsync(a => a.Action == "order.succeeded")));
    }

    [Fact(DisplayName = "Re-using an event id with different content is refused and the original stands")]
    public async Task SameEventId_DifferentPayload_IsRefused()
    {
        var (orderId, reference) = await PendingOrderAsync();
        var (body, signature) = Sign(SucceededEvent("evt_same_id_01", reference, orderId, 49m));
        Assert.Equal(HttpStatusCode.OK, (await Anonymous.SendAsync(Webhook("test", body, signature))).StatusCode);

        var (otherBody, otherSignature) = Sign(new
        {
            id = "evt_same_id_01",
            type = "payment.failed",
            reference,
            orderId,
            amount = 49m,
            currency = "USD",
            failureCode = "x",
            occurredAt = DateTime.UtcNow,
        });
        Assert.Equal(HttpStatusCode.BadRequest, (await Anonymous.SendAsync(Webhook("test", otherBody, otherSignature))).StatusCode);
        await AssertOrderStatusAsync(orderId, "Succeeded");
    }

    [Fact(DisplayName = "A notification with the wrong amount or currency never grants anything")]
    public async Task AmountOrCurrencyMismatch_GrantsNothing()
    {
        var (orderId, reference) = await PendingOrderAsync();

        foreach (var (id, amount, currency) in new[] { ("evt_amt_0001", 1m, "USD"), ("evt_amt_0002", 49m, "EUR"), ("evt_amt_0003", 48.99m, "USD") })
        {
            var (body, signature) = Sign(SucceededEvent(id, reference, orderId, amount, currency));
            Assert.Equal(HttpStatusCode.OK, (await Anonymous.SendAsync(Webhook("test", body, signature))).StatusCode);
        }

        await AssertOrderStatusAsync(orderId, "Pending");
        Assert.Equal(0, await Db(db => db.PaymentInvoices.CountAsync()));
        Assert.Equal(0, await Db(db => db.PaymentEntitlements.CountAsync()));
        Assert.Equal(3, await Db(db => db.PaymentAuditLogs.CountAsync(a => a.Action == "order.amount_mismatch")));
        Assert.Equal(3, await Db(db => db.PaymentWebhookEvents.CountAsync(e => e.Status == WebhookEventStatus.DeadLetter)));
    }

    [Fact(DisplayName = "A late failure notification cannot undo a paid order")]
    public async Task LateFailure_AfterSuccess_ChangesNothing()
    {
        var (orderId, reference) = await PendingOrderAsync();
        var (okBody, okSig) = Sign(SucceededEvent("evt_ok_000001", reference, orderId, 49m));
        await Anonymous.SendAsync(Webhook("test", okBody, okSig));

        var (failBody, failSig) = Sign(new { id = "evt_late_fail1", type = "payment.failed", reference, orderId, failureCode = "late", occurredAt = DateTime.UtcNow });
        Assert.Equal(HttpStatusCode.OK, (await Anonymous.SendAsync(Webhook("test", failBody, failSig))).StatusCode);

        await AssertOrderStatusAsync(orderId, "Succeeded");
    }

    [Fact(DisplayName = "Unknown providers answer 404; documented-but-unimplemented providers verify nothing")]
    public async Task UnknownAndStubProviders()
    {
        var (body, signature) = Sign(new { id = "evt_x", type = "payment.succeeded" });
        Assert.Equal(HttpStatusCode.NotFound, (await Anonymous.SendAsync(Webhook("nonexistent", body, signature))).StatusCode);
        foreach (var stub in new[] { "stripe", "mollie", "paytabs", "ecash" })
            Assert.Equal(HttpStatusCode.BadRequest, (await Anonymous.SendAsync(Webhook(stub, body, signature))).StatusCode);
        Assert.Equal(0, await Db(db => db.PaymentWebhookEvents.CountAsync()));
    }

    [Fact(DisplayName = "An oversized webhook body is refused")]
    public async Task OversizedBody_IsRefused()
    {
        var response = await Anonymous.SendAsync(Webhook("test", new string('a', 70 * 1024), "t=1,v1=00"));
        Assert.True(response.StatusCode is HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.BadRequest, $"got {(int)response.StatusCode}");
        Assert.Equal(0, await Db(db => db.PaymentWebhookEvents.CountAsync()));
    }

    // ── other people's data ────────────────────────────────────────────────────────────────────
    [Fact(DisplayName = "IDOR: nobody can read, cancel, refund, simulate or invoice another user's order")]
    public async Task OtherUsersOrder_LooksNonexistent()
    {
        var order = await CreateOrderAsync(PayerClient, PlanOrder("idor-key-00001"));
        var id = order.GetProperty("id").GetGuid();
        await SimulateAsync(PayerClient, id, "succeeded");
        var invoiceId = (await Expect(await PayerClient.GetAsync("/api/payments/invoices"), HttpStatusCode.OK))[0].GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NotFound, (await OtherClient.GetAsync($"/api/payments/orders/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await OtherClient.PostAsync($"/api/payments/orders/{id}/cancel", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await OtherClient.PostAsJsonAsync($"/api/payments/orders/{id}/refund-request", new { reason = "mine now" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await OtherClient.PostAsJsonAsync($"/api/payments/sandbox/orders/{id}/simulate", new { outcome = "failed" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await OtherClient.GetAsync($"/api/payments/invoices/{invoiceId}")).StatusCode);

        Assert.Equal(0, (await Expect(await OtherClient.GetAsync("/api/payments/orders"), HttpStatusCode.OK).ContinueWith(t => t.Result.GetProperty("items").GetArrayLength())));
        Assert.Equal(0, (await Expect(await OtherClient.GetAsync("/api/payments/invoices"), HttpStatusCode.OK)).GetArrayLength());
        Assert.Equal(0, (await Expect(await OtherClient.GetAsync("/api/payments/refunds"), HttpStatusCode.OK)).GetArrayLength());
        Assert.Equal(HttpStatusCode.NoContent, (await OtherClient.GetAsync("/api/payments/subscription")).StatusCode);

        // The owner's order is untouched by all of that.
        await AssertOrderStatusAsync(id, "Succeeded");
    }

    [Fact(DisplayName = "Every customer endpoint requires a login; the sandbox, quotes and orders never answer anonymous callers")]
    public async Task CustomerEndpoints_RequireLogin()
    {
        var anonymous = Anonymous;
        var id = Guid.NewGuid();
        var calls = new (HttpMethod Method, string Url)[]
        {
            (HttpMethod.Post, "/api/payments/quote"),
            (HttpMethod.Post, "/api/payments/orders"),
            (HttpMethod.Get, "/api/payments/orders"),
            (HttpMethod.Get, $"/api/payments/orders/{id}"),
            (HttpMethod.Post, $"/api/payments/orders/{id}/cancel"),
            (HttpMethod.Post, $"/api/payments/orders/{id}/refund-request"),
            (HttpMethod.Get, "/api/payments/invoices"),
            (HttpMethod.Get, "/api/payments/subscription"),
            (HttpMethod.Post, "/api/payments/subscription/cancel"),
            (HttpMethod.Post, $"/api/payments/sandbox/orders/{id}/simulate"),
        };
        foreach (var (method, url) in calls)
        {
            var response = await anonymous.SendAsync(new HttpRequestMessage(method, url) { Content = method == HttpMethod.Post ? JsonContent.Create(new { }) : null });
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{method} {url}: expected 401, got {(int)response.StatusCode}");
        }
    }

    // Owner decision 2026-11-17 (audit R-15): the catalog is the one customer endpoint a visitor may read.
    [Fact(DisplayName = "The catalog answers a visitor, with nothing about any user")]
    public async Task Catalog_IsOpenToVisitors()
    {
        var response = await Anonymous.GetAsync("/api/payments/catalog");
        var text = await response.Content.ReadAsStringAsync();

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        using var body = JsonDocument.Parse(text);
        var names = body.RootElement.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "enabled", "providers", "refundRequestWindowDays", "termsVersion" }, names);
    }

    // ── the back office ────────────────────────────────────────────────────────────────────────
    [Fact(DisplayName = "The finance back office is closed to ordinary users and anonymous callers")]
    public async Task AdminEndpoints_RequireAdminRole()
    {
        var id = Guid.NewGuid();
        var calls = new (HttpMethod Method, string Url)[]
        {
            (HttpMethod.Get, "/api/admin/payments/dashboard"),
            (HttpMethod.Get, "/api/admin/payments/orders"),
            (HttpMethod.Get, $"/api/admin/payments/orders/{id}"),
            (HttpMethod.Get, "/api/admin/payments/providers"),
            (HttpMethod.Get, "/api/admin/payments/webhooks"),
            (HttpMethod.Get, "/api/admin/payments/audit"),
            (HttpMethod.Put, "/api/admin/payments/providers/test"),
            (HttpMethod.Post, "/api/admin/payments/reconcile"),
            (HttpMethod.Post, $"/api/admin/payments/orders/{id}/refunds"),
            (HttpMethod.Post, $"/api/admin/payments/refunds/{id}/approve"),
            (HttpMethod.Post, $"/api/admin/payments/webhooks/{id}/reprocess"),
        };
        foreach (var (method, url) in calls)
        {
            HttpRequestMessage Make() => new(method, url) { Content = method == HttpMethod.Get ? null : JsonContent.Create(new { }) };
            Assert.Equal(HttpStatusCode.Forbidden, (await PayerClient.SendAsync(Make())).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous.SendAsync(Make())).StatusCode);
        }
    }

    [Fact(DisplayName = "There is no way for an administrator to mark an order paid, succeeded or delivered by hand")]
    public async Task NoManualMarkPaid()
    {
        var (orderId, _) = await PendingOrderAsync();
        foreach (var path in new[] { "mark-paid", "paid", "mark-succeeded", "succeed", "confirm", "status", "complete", "deliver", "grant" })
        {
            foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put, HttpMethod.Patch })
            {
                var response = await AdminClient.SendAsync(new HttpRequestMessage(method, $"/api/admin/payments/orders/{orderId}/{path}") { Content = JsonContent.Create(new { status = "Succeeded" }) });
                Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed, $"{method} {path}: got {(int)response.StatusCode}");
            }
        }
        await AssertOrderStatusAsync(orderId, "Pending");
    }

    [Fact(DisplayName = "Re-sync asks the provider; for a sandbox payment nobody completed it changes nothing")]
    public async Task Resync_DoesNotPayUnpaidOrders()
    {
        var (orderId, _) = await PendingOrderAsync();
        var result = await Expect(await AdminClient.PostAsync($"/api/admin/payments/orders/{orderId}/resync", null), HttpStatusCode.OK);
        Assert.NotEqual("Resolved", result.GetProperty("outcome").GetString());
        await AssertOrderStatusAsync(orderId, "Pending");
    }

    [Fact(DisplayName = "The audit table refuses UPDATE and DELETE at the database level")]
    public async Task AuditLog_IsAppendOnly()
    {
        await PendingOrderAsync();
        var update = await Assert.ThrowsAnyAsync<Exception>(() => Db(db => db.Database.ExecuteSqlRawAsync("UPDATE \"PaymentAuditLogs\" SET \"Action\" = 'tampered'")));
        Assert.Contains("append-only", update.ToString());
        var delete = await Assert.ThrowsAnyAsync<Exception>(() => Db(db => db.Database.ExecuteSqlRawAsync("DELETE FROM \"PaymentAuditLogs\"")));
        Assert.Contains("append-only", delete.ToString());
        Assert.True(await Db(db => db.PaymentAuditLogs.CountAsync()) > 0);
    }

    [Fact(DisplayName = "Secrets and card data are never stored: no webhook headers, no card fields in any payment table")]
    public async Task NoSecretsOrCardDataStored()
    {
        var (orderId, reference) = await PendingOrderAsync();
        var (body, signature) = Sign(SucceededEvent("evt_store_01", reference, orderId, 49m));
        var request = Webhook("test", body, signature);
        request.Headers.Add("Authorization", "Bearer super-secret-token");
        await Anonymous.SendAsync(request);

        var dump = string.Join("\n", await Db(async db => new[]
        {
            string.Join("|", await db.PaymentWebhookEvents.Select(e => e.Payload + e.NormalizedEvent + e.LastError).ToListAsync()),
            string.Join("|", await db.PaymentAuditLogs.Select(a => a.Details).ToListAsync()),
        }));
        Assert.DoesNotContain("super-secret-token", dump);
        Assert.DoesNotContain(WebhookSecret, dump);

        var columns = await Db(db => db.Database.SqlQueryRaw<string>(
            "SELECT column_name AS \"Value\" FROM information_schema.columns WHERE table_name LIKE 'Payment%'").ToListAsync());
        Assert.DoesNotContain(columns, c => c.Contains("Cvv", StringComparison.OrdinalIgnoreCase)
                                          || c.Contains("CardNumber", StringComparison.OrdinalIgnoreCase)
                                          || c.Contains("Pan", StringComparison.Ordinal)
                                          || c.Contains("Secret", StringComparison.OrdinalIgnoreCase));
    }
}
