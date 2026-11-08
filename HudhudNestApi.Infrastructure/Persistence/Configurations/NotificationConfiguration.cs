using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using HudhudNestApi.Domain.Notifications.Entities;

namespace HudhudNestApi.Infrastructure.Persistence.Configurations;

public sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.ToTable("Notifications");

        builder.HasKey(notification => notification.Id);

        builder.Property(notification => notification.RecipientId)
            .IsRequired();

        builder.Property(notification => notification.Type)
            .IsRequired();

        builder.Property(notification => notification.Message)
            .HasMaxLength(500)
            .IsRequired();

        builder.Property(notification => notification.Priority)
            .HasDefaultValue(HudhudNestApi.Domain.Notifications.Enums.NotificationPriority.Normal)
            // Low is the CLR default (0), so without a sentinel EF treats Low as "not set" and the database default
            // (Normal) silently replaced every Low notification on insert. Normal is the value the default would
            // produce anyway, so it is the one EF may leave out; Low and High are always written.
            .HasSentinel(HudhudNestApi.Domain.Notifications.Enums.NotificationPriority.Normal)
            .IsRequired();

        builder.Property(notification => notification.DedupeKey)
            .HasMaxLength(160);

        // One notification per (recipient, business event). Partial: keyless rows are unrestricted.
        builder.HasIndex(notification => new { notification.RecipientId, notification.DedupeKey })
            .IsUnique()
            .HasFilter("\"DedupeKey\" IS NOT NULL")
            .HasDatabaseName("UX_Notifications_Recipient_DedupeKey");

        builder.Property(notification => notification.IsRead)
            .HasDefaultValue(false)
            .IsRequired();

        builder.HasIndex(notification => new
        {
            notification.RecipientId,
            notification.IsRead,
            notification.CreatedAt
        })
            .HasDatabaseName("IX_Notifications_Recipient_Read_CreatedAt");

        builder.HasIndex(notification => notification.PropertyId)
            .HasDatabaseName("IX_Notifications_PropertyId");

        builder.HasOne(notification => notification.Recipient)
            .WithMany()
            .HasForeignKey(notification => notification.RecipientId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
