using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HudhudNestApi.Application.Payments.Services;
using HudhudNestApi.Domain.Notifications.Enums;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Integration.Tests.Payments;

/// <summary>The background side of the engine, driven directly: delivery from the outbox, safety nets, reconciliation, automatic renewals, grace and expiry.</summary>
[Trait("Feature", "Payments")]
public sealed class PaymentLifecycleTests : PaymentTestHost
{
    private Task<T> Lifecycle<T>(Func<IPaymentLifecycleService, Task<T>> action) => Factory.InScopeAsync(
        async services => await action(services.GetRequiredService<IPaymentLifecycleService>()));

    private async Task<Guid> PaidSubscriptionAsync(string key = "life-key-000001", bool autoRenew = true)
    {
        var order = await CreateOrderAsync(PayerClient, PlanOrder(key, autoRenew: autoRenew));
        var id = order.GetProperty("id").GetGuid();
        await SimulateAsync(PayerClient, id, "succeeded");
        return id;
    }

    private Task MakeRenewalDueAsync() => Db(db => db.Database.ExecuteSqlAsync($"""
        UPDATE "PaymentSubscriptions"
        SET "CurrentPeriodStart" = now() - interval '30 days', "CurrentPeriodEnd" = now() + interval '1 hour', "NextRenewalAttemptAt" = now() - interval '1 minute'
        """));

    // ── delivery safety nets ───────────────────────────────────────────────────────────────────
    [Fact(DisplayName = "A paid order whose delivery never happened is delivered by the outbox")]
    public async Task Outbox_DeliversWhatImmediateDeliveryMissed()
    {
        var orderId = await PaidSubscriptionAsync(autoRenew: false);
        // Simulate a crash between "paid" and "delivered": no entitlement, a pending outbox message, the plan not yet active.
        await Db(db => db.Database.ExecuteSqlAsync($"DELETE FROM \"PaymentEntitlements\" WHERE \"OrderId\" = {orderId}"));
        await Db(db => db.Database.ExecuteSqlAsync($"UPDATE \"PaymentOutbox\" SET \"Status\" = 'Pending', \"ProcessedAt\" = NULL, \"NextAttemptAt\" = now() - interval '1 minute' WHERE \"OrderId\" = {orderId}"));
        await Db(db => db.Database.ExecuteSqlAsync($"DELETE FROM \"PaymentSubscriptions\""));
        await Db(db => db.Database.ExecuteSqlAsync($"UPDATE \"UserAccounts\" SET \"PlanId\" = NULL, \"PlanExpiresAt\" = NULL"));

        var summary = await Lifecycle(l => l.DrainOutboxAsync(10));
        Assert.Equal(1, summary.Processed);

        Assert.Equal("Granted", (await GetOrderAsync(PayerClient, orderId)).GetProperty("entitlementStatus").GetString());
        Assert.Equal(1, await Db(db => db.PaymentSubscriptions.CountAsync()));
        // Running it again changes nothing.
        Assert.Equal(0, (await Lifecycle(l => l.DrainOutboxAsync(10))).Processed);
        Assert.Equal(1, await Db(db => db.PaymentEntitlements.CountAsync()));
    }

    [Fact(DisplayName = "A paid order with neither delivery nor outbox message is repaired and then delivered")]
    public async Task RepairMissingOutbox()
    {
        var orderId = await PaidSubscriptionAsync(autoRenew: false);
        await Db(db => db.Database.ExecuteSqlAsync($"DELETE FROM \"PaymentEntitlements\" WHERE \"OrderId\" = {orderId}"));
        await Db(db => db.Database.ExecuteSqlAsync($"DELETE FROM \"PaymentOutbox\" WHERE \"OrderId\" = {orderId}"));

        Assert.Equal(1, await Lifecycle(l => l.RepairMissingOutboxAsync(10)));
        Assert.Equal(1, await Db(db => db.PaymentOutbox.CountAsync(m => m.OrderId == orderId && m.Status == PaymentOutboxStatus.Pending)));
        Assert.Equal(1, (await Lifecycle(l => l.DrainOutboxAsync(10))).Processed);
        Assert.Equal("Granted", (await GetOrderAsync(PayerClient, orderId)).GetProperty("entitlementStatus").GetString());
        Assert.Equal(0, await Lifecycle(l => l.RepairMissingOutboxAsync(10)));
    }

    [Fact(DisplayName = "Reconciliation expires an order nobody paid and leaves a fresh one alone")]
    public async Task Reconciliation_ExpiresAbandonedOrders()
    {
        var abandoned = (await CreateOrderAsync(PayerClient, PlanOrder("abandon-key-001"))).GetProperty("id").GetGuid();
        var fresh = (await CreateOrderAsync(OtherClient, PlanOrder("fresh-key-00001"))).GetProperty("id").GetGuid();
        await Db(db => db.Database.ExecuteSqlAsync($"UPDATE \"PaymentOrders\" SET \"CreatedAt\" = now() - interval '3 hours', \"ExpiresAt\" = now() - interval '2 hours' WHERE \"Id\" = {abandoned}"));
        await Db(db => db.Database.ExecuteSqlAsync($"UPDATE \"PaymentOrders\" SET \"CreatedAt\" = now() - interval '20 minutes' WHERE \"Id\" = {fresh}"));

        var result = await Lifecycle(l => l.ReconcileOrdersAsync(10));
        Assert.Equal(2, result.Checked);
        Assert.Equal(1, result.Resolved);
        Assert.Equal(1, result.StillPending);

        Assert.Equal("Expired", (await GetOrderAsync(PayerClient, abandoned)).GetProperty("status").GetString());
        Assert.Equal("Pending", (await GetOrderAsync(OtherClient, fresh)).GetProperty("status").GetString());
    }

    [Fact(DisplayName = "A payment that completes after the order expired is still honoured")]
    public async Task LateSuccess_AfterExpiry_IsHonoured()
    {
        var orderId = (await CreateOrderAsync(PayerClient, PlanOrder("late-key-000001"))).GetProperty("id").GetGuid();
        var reference = await ReferenceOfAsync(orderId);
        await Db(db => db.Database.ExecuteSqlAsync($"UPDATE \"PaymentOrders\" SET \"CreatedAt\" = now() - interval '3 hours', \"ExpiresAt\" = now() - interval '2 hours' WHERE \"Id\" = {orderId}"));
        await Lifecycle(l => l.ReconcileOrdersAsync(10));
        Assert.Equal("Expired", (await GetOrderAsync(PayerClient, orderId)).GetProperty("status").GetString());

        var (body, signature) = Sign(SucceededEvent("evt_late_ok_01", reference, orderId, 49m));
        Assert.Equal(HttpStatusCode.OK, (await Anonymous.SendAsync(Webhook("test", body, signature))).StatusCode);

        // The customer paid; the provider says so. Money received is never ignored because of a timeout on our side.
        Assert.Equal("Succeeded", (await GetOrderAsync(PayerClient, orderId)).GetProperty("status").GetString());
        Assert.Equal(1, await Db(db => db.PaymentInvoices.CountAsync()));
    }

    // ── automatic renewal ──────────────────────────────────────────────────────────────────────
    [Fact(DisplayName = "A due renewal charges the stored method once, extends the period and issues a second invoice")]
    public async Task Renewal_Succeeds()
    {
        await PaidSubscriptionAsync();
        await MakeRenewalDueAsync();
        var endBefore = await Db(db => db.PaymentSubscriptions.Select(s => s.CurrentPeriodEnd).SingleAsync());

        var summary = await Lifecycle(l => l.ProcessRenewalsAsync(10));
        Assert.Equal(1, summary.Processed);

        var renewal = await Db(db => db.PaymentOrders.AsNoTracking().SingleAsync(o => o.IsRenewal));
        Assert.Equal(PaymentOrderStatus.Succeeded, renewal.Status);
        Assert.Equal(49m, renewal.TotalAmount);
        var sub = await Db(db => db.PaymentSubscriptions.AsNoTracking().SingleAsync());
        Assert.True(sub.CurrentPeriodEnd > endBefore.AddDays(20));
        Assert.Equal(PaymentSubscriptionStatus.Active, sub.Status);
        Assert.Equal(2, await Db(db => db.PaymentInvoices.CountAsync()));

        // Running the sweep again does not charge a second time.
        Assert.Equal(0, (await Lifecycle(l => l.ProcessRenewalsAsync(10))).Processed);
        Assert.Equal(1, await Db(db => db.PaymentOrders.CountAsync(o => o.IsRenewal)));
    }

    [Fact(DisplayName = "Renewal is never above the price the customer agreed to; it pauses and asks again")]
    public async Task Renewal_PauseWhenPriceRose()
    {
        await PaidSubscriptionAsync();
        await MakeRenewalDueAsync();
        await Db(db => db.Database.ExecuteSqlAsync($"UPDATE \"Plans\" SET \"PriceUsd\" = 59 WHERE \"Tier\" = 'basic'"));

        await Lifecycle(l => l.ProcessRenewalsAsync(10));

        Assert.Equal(0, await Db(db => db.PaymentOrders.CountAsync(o => o.IsRenewal)));
        var sub = await Db(db => db.PaymentSubscriptions.AsNoTracking().SingleAsync());
        Assert.False(sub.AutoRenew);
        Assert.Equal(RenewalAuthorizationStatus.Revoked, sub.RenewalAuthorization);
        Assert.Equal(1, await Db(db => db.Notifications.CountAsync(n => n.RecipientId == Payer.Id && n.Type == NotificationType.SubscriptionRenewalNeedsApproval)));
    }

    [Fact(DisplayName = "A declined renewal keeps the benefits during the grace window, retries on a schedule, then expires")]
    public async Task Renewal_Declined_GraceThenExpiry()
    {
        await PaidSubscriptionAsync();
        await Db(db => db.Database.ExecuteSqlAsync($"UPDATE \"PaymentSubscriptions\" SET \"ConsentPaymentMethodRef\" = 'test_pm_fail'"));
        await MakeRenewalDueAsync();

        await Lifecycle(l => l.ProcessRenewalsAsync(10));

        var sub = await Db(db => db.PaymentSubscriptions.AsNoTracking().SingleAsync());
        Assert.Equal(PaymentSubscriptionStatus.PastDue, sub.Status);
        Assert.Equal(1, sub.RenewalAttempts);
        Assert.NotNull(sub.GraceEndsAt);
        Assert.NotNull(sub.NextRenewalAttemptAt);
        Assert.Equal(1, await Db(db => db.Notifications.CountAsync(n => n.RecipientId == Payer.Id && n.Type == NotificationType.SubscriptionRenewalFailed)));
        Assert.Equal(PaymentOrderStatus.Failed, (await Db(db => db.PaymentOrders.AsNoTracking().SingleAsync(o => o.IsRenewal))).Status);

        // Benefits continue while the customer can still fix the card.
        var me = await Expect(await PayerClient.GetAsync("/api/users/me"), HttpStatusCode.OK);
        Assert.Equal("Active", me.GetProperty("planStatus").GetString());

        // The grace window closes without a payment.
        await Db(db => db.Database.ExecuteSqlAsync($"UPDATE \"PaymentSubscriptions\" SET \"GraceEndsAt\" = now() - interval '1 minute'"));
        Assert.Equal(1, (await Lifecycle(l => l.FinalizeSubscriptionsAsync(10))).Processed);
        Assert.Equal(PaymentSubscriptionStatus.Expired, (await Db(db => db.PaymentSubscriptions.AsNoTracking().SingleAsync())).Status);
    }

    [Fact(DisplayName = "A subscription cancelled by the customer is not renewed and expires at the end of the paid period")]
    public async Task CancelledSubscription_IsNotRenewed()
    {
        await PaidSubscriptionAsync();
        await Expect(await PayerClient.PostAsync("/api/payments/subscription/cancel", null), HttpStatusCode.OK);
        await MakeRenewalDueAsync();

        await Lifecycle(l => l.ProcessRenewalsAsync(10));
        Assert.Equal(0, await Db(db => db.PaymentOrders.CountAsync(o => o.IsRenewal)));

        await Db(db => db.Database.ExecuteSqlAsync($"UPDATE \"PaymentSubscriptions\" SET \"CurrentPeriodEnd\" = now() - interval '1 minute'"));
        await Lifecycle(l => l.FinalizeSubscriptionsAsync(10));
        Assert.Equal(PaymentSubscriptionStatus.Cancelled, (await Db(db => db.PaymentSubscriptions.AsNoTracking().SingleAsync())).Status);
    }

    [Fact(DisplayName = "A subscription without a documented renewal consent is never charged automatically")]
    public async Task NoConsent_NoAutomaticCharge()
    {
        await PaidSubscriptionAsync(autoRenew: false);
        var sub = await Db(db => db.PaymentSubscriptions.AsNoTracking().SingleAsync());
        Assert.False(sub.AutoRenew);
        Assert.Equal(RenewalAuthorizationStatus.None, sub.RenewalAuthorization);

        await MakeRenewalDueAsync();
        Assert.Equal(0, (await Lifecycle(l => l.ProcessRenewalsAsync(10))).Processed);
        Assert.Equal(0, await Db(db => db.PaymentOrders.CountAsync(o => o.IsRenewal)));
    }

    [Fact(DisplayName = "Renewal consent needs the current terms version")]
    public async Task Consent_RequiresCurrentTerms()
    {
        var response = await PayerClient.PostAsync("/api/payments/orders", System.Net.Http.Json.JsonContent.Create(new
        {
            productType = "PlanSubscription",
            planTier = "basic",
            interval = "Monthly",
            currencyCode = "USD",
            providerCode = "test",
            idempotencyKey = "terms-key-00001",
            renewalConsent = new { accepted = true, termsVersion = "1999-01-01" },
        }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(0, await Db(db => db.PaymentOrders.CountAsync()));
    }
}
