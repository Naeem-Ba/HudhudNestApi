using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Payments.Enums;

namespace HudhudNestApi.Integration.Tests.Payments;

/// <summary>One-off listing products (featured placement, extension) reuse the platform's existing fee rules and delivery.</summary>
[Trait("Feature", "Payments")]
public sealed class PaymentListingFeeTests : PaymentTestHost
{
    private async Task<Guid> PublishedListingAsync(Guid ownerId)
    {
        var id = await Factory.SeedPropertyAsync(ownerId);
        await Db(db => db.Properties.Where(p => p.Id == id).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.IsPublished, true)
            .SetProperty(p => p.Status, PropertyStatus.Available)));
        return id;
    }

    private static object FeaturedOrder(Guid propertyId, string key) => new
    {
        productType = "FeaturedListing",
        propertyId,
        interval = "OneTime",
        currencyCode = "USD",
        providerCode = "test",
        idempotencyKey = key,
    };

    [Fact(DisplayName = "Featured placement: paid through the gateway, the listing becomes featured and the order is invoiced")]
    public async Task FeaturedListing_EndToEnd()
    {
        var propertyId = await PublishedListingAsync(Payer.Id);

        var quote = await Expect(await PayerClient.PostAsJsonAsync("/api/payments/quote", new { productType = "FeaturedListing", propertyId, interval = "OneTime", currencyCode = "USD" }), HttpStatusCode.OK);
        Assert.True(quote.GetProperty("totalAmount").GetDecimal() > 0m);

        var order = await CreateOrderAsync(PayerClient, FeaturedOrder(propertyId, "feat-key-000001"));
        var orderId = order.GetProperty("id").GetGuid();
        Assert.False(await Db(db => db.Properties.Where(p => p.Id == propertyId).Select(p => p.IsFeatured).SingleAsync())); // not before payment

        await SimulateAsync(PayerClient, orderId, "succeeded");

        Assert.Equal("Granted", (await GetOrderAsync(PayerClient, orderId)).GetProperty("entitlementStatus").GetString());
        Assert.True(await Db(db => db.Properties.Where(p => p.Id == propertyId).Select(p => p.IsFeatured).SingleAsync()));
        Assert.Equal(1, await Db(db => db.PaymentInvoices.CountAsync()));
    }

    [Fact(DisplayName = "Asking twice for the same listing's featured placement reuses the open order")]
    public async Task OpenFeeOrder_IsReused()
    {
        var propertyId = await PublishedListingAsync(Payer.Id);
        var first = await CreateOrderAsync(PayerClient, FeaturedOrder(propertyId, "feat-key-000002"));
        var second = await CreateOrderAsync(PayerClient, FeaturedOrder(propertyId, "feat-key-000003"));
        Assert.Equal(first.GetProperty("id").GetGuid(), second.GetProperty("id").GetGuid());
        Assert.Equal(1, await Db(db => db.PaymentOrders.CountAsync()));
    }

    [Fact(DisplayName = "Nobody can buy a featured placement for someone else's listing, and an unknown listing is refused")]
    public async Task FeaturedListing_OnlyForOwner()
    {
        var propertyId = await PublishedListingAsync(Payer.Id);

        var stranger = await OtherClient.PostAsJsonAsync("/api/payments/orders", FeaturedOrder(propertyId, "feat-key-000004"));
        Assert.True(stranger.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Conflict, $"got {(int)stranger.StatusCode}");

        var unknown = await PayerClient.PostAsJsonAsync("/api/payments/orders", FeaturedOrder(Guid.NewGuid(), "feat-key-000005"));
        Assert.True(unknown.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity, $"got {(int)unknown.StatusCode}");

        Assert.Equal(0, await Db(db => db.PaymentOrders.CountAsync()));
    }

    [Fact(DisplayName = "A listing that was sold while the customer paid is not promoted: the payment is refunded automatically")]
    public async Task UndeliverablePurchase_RaisesARefund()
    {
        var propertyId = await PublishedListingAsync(Payer.Id);
        var orderId = (await CreateOrderAsync(PayerClient, FeaturedOrder(propertyId, "feat-key-000006"))).GetProperty("id").GetGuid();
        await Db(db => db.Properties.Where(p => p.Id == propertyId).ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, PropertyStatus.Sold)));

        await SimulateAsync(PayerClient, orderId, "succeeded");

        var order = await GetOrderAsync(PayerClient, orderId);
        Assert.Equal("Failed", order.GetProperty("entitlementStatus").GetString());
        Assert.False(await Db(db => db.Properties.Where(p => p.Id == propertyId).Select(p => p.IsFeatured).SingleAsync()));
        var refunds = await Db(db => db.PaymentRefunds.AsNoTracking().Where(r => r.OrderId == orderId).ToListAsync());
        Assert.Single(refunds);
        Assert.Equal(RefundSource.System, refunds[0].Source);
        Assert.Equal(order.GetProperty("totalAmount").GetDecimal(), refunds[0].Amount);
    }

    [Fact(DisplayName = "Extension fees follow the same path")]
    public async Task ListingExtension_EndToEnd()
    {
        var propertyId = await PublishedListingAsync(Payer.Id);
        // The existing fee rule only quotes an extension when the listing is expiring soon or already expired.
        await Db(db => db.Properties.Where(p => p.Id == propertyId).ExecuteUpdateAsync(s => s
            .SetProperty(p => p.ExpiresAt, DateTime.UtcNow.AddDays(2))));
        var order = await CreateOrderAsync(PayerClient, new
        {
            productType = "ListingExtension",
            propertyId,
            interval = "OneTime",
            currencyCode = "USD",
            providerCode = "test",
            idempotencyKey = "ext-key-0000001",
        });
        var orderId = order.GetProperty("id").GetGuid();
        await SimulateAsync(PayerClient, orderId, "succeeded");
        Assert.Equal("Granted", (await GetOrderAsync(PayerClient, orderId)).GetProperty("entitlementStatus").GetString());
    }
}
