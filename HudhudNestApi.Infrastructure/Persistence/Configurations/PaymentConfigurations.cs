using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Payments.Entities;
using HudhudNestApi.Domain.Plans.Entities;
using HudhudNestApi.Domain.Transactions.Entities;
using HudhudNestApi.Domain.Users.Entities;
using HudhudNestApi.Infrastructure.Payments;

namespace HudhudNestApi.Infrastructure.Persistence.Configurations;

// Electronic payments. Conventions used by every table below:
//  - enums are stored as short strings (readable in SQL, a new value never needs a data migration);
//  - money is decimal(18,4), rates decimal(28,12), percentages decimal(7,4);
//  - every foreign key is Restrict: money history is never removed by a cascade from elsewhere;
//  - rows that change under concurrency carry the PostgreSQL xmin row version;
//  - CHECK constraints repeat the rules the domain already enforces (defence in depth).

internal static class PaymentModel
{
    public static PropertyBuilder<decimal> Money(this PropertyBuilder<decimal> p) => p.HasPrecision(18, 4);
    public static PropertyBuilder<decimal?> Money(this PropertyBuilder<decimal?> p) => p.HasPrecision(18, 4);

    public static void RowVersion<T>(this EntityTypeBuilder<T> builder) where T : class
        => builder.Property<uint>("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsRowVersion();
}

public sealed class PaymentOrderConfiguration : IEntityTypeConfiguration<PaymentOrder>
{
    public void Configure(EntityTypeBuilder<PaymentOrder> builder)
    {
        builder.ToTable("PaymentOrders", t =>
        {
            t.HasCheckConstraint("CK_PaymentOrders_Amounts", "\"UnitAmount\" >= 0 AND \"DiscountAmount\" >= 0 AND \"TaxAmount\" >= 0 AND \"TotalAmount\" >= 0 AND \"TotalAmountUsd\" >= 0");
            t.HasCheckConstraint("CK_PaymentOrders_Refunded", "\"RefundedAmount\" >= 0 AND \"RefundedAmount\" <= \"TotalAmount\"");
            t.HasCheckConstraint("CK_PaymentOrders_Currency", "char_length(\"CurrencyCode\") = 3");
            t.HasCheckConstraint("CK_PaymentOrders_PaidHasDate", "\"Status\" NOT IN ('Succeeded', 'RefundPending', 'PartiallyRefunded', 'Refunded') OR \"PaidAt\" IS NOT NULL");
        });
        builder.HasKey(o => o.Id);

        builder.Property(o => o.OrderNumber).IsRequired().HasMaxLength(32);
        builder.Property(o => o.ProductType).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(o => o.ProductCode).HasMaxLength(60);
        builder.Property(o => o.Description).IsRequired().HasMaxLength(300);
        builder.Property(o => o.BillingInterval).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(o => o.CurrencyCode).IsRequired().HasMaxLength(3);
        builder.Property(o => o.UnitAmount).Money();
        builder.Property(o => o.DiscountAmount).Money();
        builder.Property(o => o.TaxAmount).Money();
        builder.Property(o => o.TotalAmount).Money();
        builder.Property(o => o.TotalAmountUsd).Money();
        builder.Property(o => o.RefundedAmount).Money();
        builder.Property(o => o.TaxRatePercent).HasPrecision(7, 4);
        builder.Property(o => o.ExchangeRateToUsd).HasPrecision(28, 12);
        builder.Property(o => o.PriceSource).IsRequired().HasMaxLength(120);
        builder.Property(o => o.Status).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(o => o.Channel).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(o => o.ProviderCode).HasMaxLength(40);
        builder.Property(o => o.IdempotencyKey).IsRequired().HasMaxLength(100);
        builder.Property(o => o.CorrelationId).IsRequired().HasMaxLength(64);
        builder.Property(o => o.FailureCode).HasMaxLength(100);
        builder.Property(o => o.ConsentTermsVersion).HasMaxLength(40);

        builder.Ignore(o => o.IsPaid);
        builder.Ignore(o => o.IsOpen);
        builder.Ignore(o => o.RefundableAmount);

        builder.HasOne<UserAccount>().WithMany().HasForeignKey(o => o.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Plan>().WithMany().HasForeignKey(o => o.PlanId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Property>().WithMany().HasForeignKey(o => o.PropertyId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Transaction>().WithMany().HasForeignKey(o => o.FeeTransactionId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(o => o.OrderNumber).IsUnique();
        // A retried "pay" tap with the same key returns the first order instead of creating a second one.
        builder.HasIndex(o => new { o.UserId, o.IdempotencyKey }).IsUnique();
        builder.HasIndex(o => new { o.UserId, o.CreatedAt });
        builder.HasIndex(o => new { o.Status, o.CreatedAt });
        builder.HasIndex(o => new { o.ProviderCode, o.Status });
        builder.HasIndex(o => o.PropertyId).HasFilter("\"PropertyId\" IS NOT NULL");
        builder.HasIndex(o => o.SubscriptionId).HasFilter("\"SubscriptionId\" IS NOT NULL");
        builder.HasIndex(o => o.PaidAt).HasFilter("\"PaidAt\" IS NOT NULL");

        builder.RowVersion();
    }
}

public sealed class PaymentTransactionConfiguration : IEntityTypeConfiguration<PaymentTransaction>
{
    public void Configure(EntityTypeBuilder<PaymentTransaction> builder)
    {
        builder.ToTable("PaymentTransactions", t =>
        {
            t.HasCheckConstraint("CK_PaymentTransactions_Amount", "\"Amount\" >= 0");
            t.HasCheckConstraint("CK_PaymentTransactions_Currency", "char_length(\"CurrencyCode\") = 3");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.ProviderCode).IsRequired().HasMaxLength(40);
        builder.Property(x => x.ProviderReference).IsRequired().HasMaxLength(200);
        builder.Property(x => x.ProviderPaymentId).HasMaxLength(200);
        builder.Property(x => x.Amount).Money();
        builder.Property(x => x.CurrencyCode).IsRequired().HasMaxLength(3);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.RawStatus).HasMaxLength(100);
        builder.Property(x => x.FailureCode).HasMaxLength(100);
        builder.Property(x => x.CheckoutUrl).HasMaxLength(2000);
        // A provider token/reference for a stored method — never a card number (this system never receives one).
        builder.Property(x => x.PaymentMethodRef).HasMaxLength(200);

        builder.HasOne<PaymentOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);

        // The pair that identifies a provider-side payment: a replayed notification can only ever hit one row.
        builder.HasIndex(x => new { x.ProviderCode, x.ProviderReference }).IsUnique();
        builder.HasIndex(x => new { x.OrderId, x.Kind });
        builder.HasIndex(x => new { x.ProviderCode, x.ProviderPaymentId }).HasFilter("\"ProviderPaymentId\" IS NOT NULL");

        builder.RowVersion();
    }
}

public sealed class PaymentRefundConfiguration : IEntityTypeConfiguration<PaymentRefund>
{
    public void Configure(EntityTypeBuilder<PaymentRefund> builder)
    {
        builder.ToTable("PaymentRefunds", t =>
        {
            t.HasCheckConstraint("CK_PaymentRefunds_Amount", "\"Amount\" > 0");
            t.HasCheckConstraint("CK_PaymentRefunds_Currency", "char_length(\"CurrencyCode\") = 3");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Amount).Money();
        builder.Property(x => x.CurrencyCode).IsRequired().HasMaxLength(3);
        builder.Property(x => x.Reason).IsRequired().HasMaxLength(500);
        builder.Property(x => x.Source).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.DecisionNote).HasMaxLength(1000);
        builder.Property(x => x.ProviderRefundReference).HasMaxLength(200);
        builder.Property(x => x.FailureReason).HasMaxLength(500);
        builder.Property(x => x.IdempotencyKey).IsRequired().HasMaxLength(120);

        builder.HasOne<PaymentOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.RequestedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.DecidedByUserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.IdempotencyKey).IsUnique();
        builder.HasIndex(x => new { x.OrderId, x.Status });
        builder.HasIndex(x => new { x.Status, x.CreatedAt });
        builder.HasIndex(x => x.ProviderRefundReference).HasFilter("\"ProviderRefundReference\" IS NOT NULL");

        builder.RowVersion();
    }
}

public sealed class PaymentWebhookEventConfiguration : IEntityTypeConfiguration<PaymentWebhookEvent>
{
    public void Configure(EntityTypeBuilder<PaymentWebhookEvent> builder)
    {
        builder.ToTable("PaymentWebhookEvents", t =>
        {
            t.HasCheckConstraint("CK_PaymentWebhookEvents_Attempts", "\"Attempts\" >= 0");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ProviderCode).IsRequired().HasMaxLength(40);
        builder.Property(x => x.ProviderEventId).IsRequired().HasMaxLength(200);
        builder.Property(x => x.EventType).IsRequired().HasMaxLength(100);
        builder.Property(x => x.PayloadHash).IsRequired().HasMaxLength(64);
        builder.Property(x => x.Payload).IsRequired().HasMaxLength(32_000);
        builder.Property(x => x.NormalizedEvent).IsRequired().HasMaxLength(8_000);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.LastError).HasMaxLength(1000);
        builder.Property(x => x.CorrelationId).HasMaxLength(64);

        builder.Ignore(x => x.IsFinal);

        builder.HasOne<PaymentOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);

        // Exactly-once: the same provider event can be stored only once, however often it is delivered.
        builder.HasIndex(x => new { x.ProviderCode, x.ProviderEventId }).IsUnique();
        builder.HasIndex(x => new { x.Status, x.NextAttemptAt });
        builder.HasIndex(x => x.OrderId).HasFilter("\"OrderId\" IS NOT NULL");
        builder.HasIndex(x => x.ReceivedAt);

        builder.RowVersion();
    }
}

public sealed class PaymentOutboxMessageConfiguration : IEntityTypeConfiguration<PaymentOutboxMessage>
{
    public void Configure(EntityTypeBuilder<PaymentOutboxMessage> builder)
    {
        builder.ToTable("PaymentOutbox");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Type).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.DedupeKey).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.LastError).HasMaxLength(1000);

        builder.HasOne<PaymentOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);

        // One "deliver this order" message per order, whatever races to create it.
        builder.HasIndex(x => x.DedupeKey).IsUnique();
        builder.HasIndex(x => new { x.Status, x.NextAttemptAt });
        builder.HasIndex(x => x.OrderId);

        builder.RowVersion();
    }
}

public sealed class PaymentEntitlementConfiguration : IEntityTypeConfiguration<PaymentEntitlement>
{
    public void Configure(EntityTypeBuilder<PaymentEntitlement> builder)
    {
        builder.ToTable("PaymentEntitlements");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ProductType).HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.FailureReason).HasMaxLength(500);

        builder.HasOne<PaymentOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Plan>().WithMany().HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);

        // An order buys at most one entitlement — delivery can be retried but never doubled.
        builder.HasIndex(x => x.OrderId).IsUnique();
        builder.HasIndex(x => new { x.UserId, x.Status });
        builder.HasIndex(x => x.Status).HasFilter("\"Status\" = 'Failed'");

        builder.RowVersion();
    }
}

public sealed class PaymentSubscriptionConfiguration : IEntityTypeConfiguration<PaymentSubscription>
{
    public void Configure(EntityTypeBuilder<PaymentSubscription> builder)
    {
        builder.ToTable("PaymentSubscriptions", t =>
        {
            t.HasCheckConstraint("CK_PaymentSubscriptions_Period", "\"CurrentPeriodEnd\" > \"CurrentPeriodStart\"");
            t.HasCheckConstraint("CK_PaymentSubscriptions_Attempts", "\"RenewalAttempts\" >= 0");
            t.HasCheckConstraint("CK_PaymentSubscriptions_Consent", "\"RenewalAuthorization\" <> 'Authorized' OR (\"ConsentAcceptedAt\" IS NOT NULL AND \"ConsentAmount\" IS NOT NULL AND \"ConsentCurrencyCode\" IS NOT NULL)");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.PlanTier).IsRequired().HasMaxLength(30);
        builder.Property(x => x.Interval).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.PendingPlanTier).HasMaxLength(30);
        builder.Property(x => x.RenewalAuthorization).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.ConsentTermsVersion).HasMaxLength(40);
        builder.Property(x => x.ConsentAmount).Money();
        builder.Property(x => x.ConsentCurrencyCode).HasMaxLength(3);
        builder.Property(x => x.ConsentProviderCode).HasMaxLength(40);
        builder.Property(x => x.ConsentPaymentMethodRef).HasMaxLength(200);

        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Plan>().WithMany().HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Plan>().WithMany().HasForeignKey(x => x.PendingPlanId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<PaymentOrder>().WithMany().HasForeignKey(x => x.LatestOrderId).OnDelete(DeleteBehavior.Restrict);

        // One live subscription per user: two simultaneous first payments cannot open two.
        builder.HasIndex(x => x.UserId)
            .IsUnique()
            .HasDatabaseName("IX_PaymentSubscriptions_OneLivePerUser")
            .HasFilter("\"Status\" IN ('Active', 'PastDue')");
        builder.HasIndex(x => new { x.Status, x.NextRenewalAttemptAt });
        builder.HasIndex(x => new { x.Status, x.CurrentPeriodEnd });

        builder.RowVersion();
    }
}

public sealed class PaymentInvoiceConfiguration : IEntityTypeConfiguration<PaymentInvoice>
{
    public void Configure(EntityTypeBuilder<PaymentInvoice> builder)
    {
        builder.ToTable("PaymentInvoices", t =>
        {
            t.HasCheckConstraint("CK_PaymentInvoices_Amounts", "\"NetAmount\" >= 0 AND \"TaxAmount\" >= 0 AND \"GrossAmount\" >= 0");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Number).IsRequired().HasMaxLength(30);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.SellerName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.SellerAddress).IsRequired().HasMaxLength(500);
        builder.Property(x => x.SellerTaxId).HasMaxLength(60);
        builder.Property(x => x.SellerCountry).IsRequired().HasMaxLength(2);
        builder.Property(x => x.CustomerName).IsRequired().HasMaxLength(200);
        builder.Property(x => x.CustomerEmail).HasMaxLength(256);
        builder.Property(x => x.CustomerCountry).HasMaxLength(2);
        builder.Property(x => x.Description).IsRequired().HasMaxLength(300);
        builder.Property(x => x.CurrencyCode).IsRequired().HasMaxLength(3);
        builder.Property(x => x.NetAmount).Money();
        builder.Property(x => x.TaxAmount).Money();
        builder.Property(x => x.GrossAmount).Money();
        builder.Property(x => x.TaxRatePercent).HasPrecision(7, 4);
        builder.Property(x => x.PaymentReference).HasMaxLength(200);

        builder.HasOne<PaymentOrder>().WithMany().HasForeignKey(x => x.OrderId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<PaymentInvoice>().WithMany().HasForeignKey(x => x.RelatedInvoiceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<PaymentRefund>().WithMany().HasForeignKey(x => x.RefundId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<PaymentSubscription>().WithMany().HasForeignKey(x => x.SubscriptionId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.Number).IsUnique();
        // One invoice per order and one credit note per refund, however often the settlement is retried.
        builder.HasIndex(x => x.OrderId).IsUnique().HasDatabaseName("IX_PaymentInvoices_OneInvoicePerOrder").HasFilter("\"Kind\" = 'Invoice'");
        builder.HasIndex(x => x.RefundId).IsUnique().HasDatabaseName("IX_PaymentInvoices_OneCreditNotePerRefund").HasFilter("\"RefundId\" IS NOT NULL");
        builder.HasIndex(x => new { x.UserId, x.IssuedAt });
    }
}

public sealed class PaymentAuditLogConfiguration : IEntityTypeConfiguration<PaymentAuditLog>
{
    public void Configure(EntityTypeBuilder<PaymentAuditLog> builder)
    {
        builder.ToTable("PaymentAuditLogs");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.ActorType).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.Action).IsRequired().HasMaxLength(80);
        builder.Property(x => x.Details).HasMaxLength(4000);
        builder.Property(x => x.CorrelationId).HasMaxLength(64);

        // Deliberately NO foreign keys: an audit row must be writable and survive whatever happens to the row it describes.
        builder.HasIndex(x => new { x.OrderId, x.OccurredAt }).HasFilter("\"OrderId\" IS NOT NULL");
        builder.HasIndex(x => x.RefundId).HasFilter("\"RefundId\" IS NOT NULL");
        builder.HasIndex(x => x.OccurredAt);
        builder.HasIndex(x => x.Action);
    }
}

public sealed class PaymentProviderSettingConfiguration : IEntityTypeConfiguration<PaymentProviderSetting>
{
    public void Configure(EntityTypeBuilder<PaymentProviderSetting> builder)
    {
        builder.ToTable("PaymentProviderSettings");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Code).IsRequired().HasMaxLength(40);
        builder.Property(x => x.DisplayName).IsRequired().HasMaxLength(100);
        builder.Property(x => x.Environment).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(x => x.Currencies).HasColumnType("text[]");
        builder.Property(x => x.Countries).HasColumnType("text[]");
        builder.Property(x => x.BusinessApprovalNote).HasMaxLength(500);

        builder.HasIndex(x => x.Code).IsUnique();

        builder.RowVersion();
    }
}

/// <summary>Gapless document numbers: one row per counter, incremented inside the issuing transaction (see PaymentStore.NextInvoiceNumberAsync).</summary>
public sealed class PaymentNumberCounterConfiguration : IEntityTypeConfiguration<PaymentNumberCounter>
{
    public void Configure(EntityTypeBuilder<PaymentNumberCounter> builder)
    {
        builder.ToTable("PaymentNumberCounters", t => t.HasCheckConstraint("CK_PaymentNumberCounters_Value", "\"LastValue\" >= 0"));
        builder.HasKey(x => x.Key);
        builder.Property(x => x.Key).HasMaxLength(40);
    }
}
