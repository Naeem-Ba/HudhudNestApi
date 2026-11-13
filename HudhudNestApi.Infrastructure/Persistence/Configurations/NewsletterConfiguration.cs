using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using HudhudNestApi.Domain.Compliance.Entities;
using HudhudNestApi.Domain.Newsletter.Entities;
using HudhudNestApi.Domain.Users.Entities;

namespace HudhudNestApi.Infrastructure.Persistence.Configurations;

public sealed class NewsletterSubscriptionConfiguration : IEntityTypeConfiguration<NewsletterSubscription>
{
    public void Configure(EntityTypeBuilder<NewsletterSubscription> builder)
    {
        builder.ToTable("NewsletterSubscriptions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Email).HasMaxLength(NewsletterSubscription.MaxEmailLength);
        builder.Property(x => x.EmailHash).IsRequired().HasMaxLength(64);
        builder.Property(x => x.Status).IsRequired().HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Language).IsRequired().HasMaxLength(8);
        builder.Property(x => x.PolicyVersion).IsRequired().HasMaxLength(64);
        builder.Property(x => x.ConfirmationTokenHash).HasMaxLength(64);
        builder.Property(x => x.UnsubscribeToken).IsRequired().HasMaxLength(64);

        // One row per address: repeated sign-ups update the same row, never duplicate it.
        builder.HasIndex(x => x.EmailHash).IsUnique();
        builder.HasIndex(x => x.UnsubscribeToken).IsUnique();
        builder.HasIndex(x => x.ConfirmationTokenHash);
        builder.HasIndex(x => x.UserId);
        builder.HasIndex(x => new { x.Status, x.UnsubscribedAtUtc });

        // SetNull, not cascade: deleting (anonymising) an account must not delete the withdrawal evidence.
        builder.HasOne<UserAccount>()
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasMany(x => x.Events)
            .WithOne()
            .HasForeignKey(e => e.SubscriptionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(x => x.Events).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

public sealed class NewsletterConsentEventConfiguration : IEntityTypeConfiguration<NewsletterConsentEvent>
{
    public void Configure(EntityTypeBuilder<NewsletterConsentEvent> builder)
    {
        builder.ToTable("NewsletterConsentEvents");
        builder.HasKey(x => x.Id);
        // The domain sets the id; a new event found in the tracked Events collection must be INSERTed, not updated.
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Type).IsRequired().HasConversion<string>().HasMaxLength(24);
        builder.Property(x => x.Source).IsRequired().HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.Method).IsRequired().HasConversion<string>().HasMaxLength(32);
        builder.Property(x => x.PolicyVersion).HasMaxLength(64);
        builder.Property(x => x.Language).HasMaxLength(8);
        builder.HasIndex(x => new { x.SubscriptionId, x.OccurredAtUtc });
    }
}

public sealed class LegalHoldConfiguration : IEntityTypeConfiguration<LegalHold>
{
    public void Configure(EntityTypeBuilder<LegalHold> builder)
    {
        builder.ToTable("LegalHolds");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Reason).IsRequired().HasMaxLength(LegalHold.MaxReasonLength);
        builder.HasIndex(x => new { x.UserAccountId, x.ReleasedAtUtc });

        builder.HasOne<UserAccount>()
            .WithMany()
            .HasForeignKey(x => x.UserAccountId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
