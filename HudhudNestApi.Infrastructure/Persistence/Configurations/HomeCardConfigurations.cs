using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using HudhudNestApi.Domain.Marketing.Entities;

namespace HudhudNestApi.Infrastructure.Persistence.Configurations;

public sealed class HomeCardConfiguration : IEntityTypeConfiguration<HomeCard>
{
    public void Configure(EntityTypeBuilder<HomeCard> builder)
    {
        builder.ToTable("HomeCards");
        builder.HasKey(c => c.Id);

        builder.Property(c => c.Status).HasConversion<string>().HasMaxLength(12).IsRequired();
        builder.Property(c => c.AccountAudience).HasConversion<string>().HasMaxLength(12).IsRequired();
        builder.Property(c => c.Badge).HasConversion<string>().HasMaxLength(12).IsRequired();
        builder.Property(c => c.Intents).HasConversion<int>().IsRequired();
        builder.Property(c => c.TimeZoneId).HasMaxLength(64).IsRequired();
        builder.Property(c => c.ImageUrl).HasMaxLength(500);
        builder.Property(c => c.ImagePublicId).HasMaxLength(300);
        builder.Property(c => c.LinkUrl).HasMaxLength(HomeCard.LinkMaxLength);

        // Native integer[]: the governorates the card is aimed at (empty = everywhere).
        builder.Property(c => c.TargetGovernorateIds)
            .HasColumnType("integer[]")
            .HasDefaultValueSql("'{}'::integer[]")
            .IsRequired();

        builder.HasMany(c => c.Translations).WithOne().HasForeignKey(t => t.HomeCardId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(c => c.Translations).HasField("_translations").UsePropertyAccessMode(PropertyAccessMode.Field);

        // The public read: live cards only. Partial, because drafts and archived cards are the majority over time.
        builder.HasIndex(c => new { c.StartsAtUtc, c.EndsAtUtc })
            .HasFilter("\"Status\" = 'Published' AND \"IsDeleted\" = FALSE")
            .HasDatabaseName("IX_HomeCards_Live");
    }
}

public sealed class HomeCardTranslationConfiguration : IEntityTypeConfiguration<HomeCardTranslation>
{
    public void Configure(EntityTypeBuilder<HomeCardTranslation> builder)
    {
        builder.ToTable("HomeCardTranslations");
        builder.HasKey(t => new { t.HomeCardId, t.Language });
        builder.Property(t => t.Language).HasMaxLength(2).IsRequired();
        builder.Property(t => t.Title).HasMaxLength(HomeCard.TitleMaxLength).IsRequired();
        builder.Property(t => t.Description).HasMaxLength(HomeCard.DescriptionMaxLength).IsRequired();
        builder.Property(t => t.CtaLabel).HasMaxLength(HomeCard.CtaMaxLength);
        builder.Property(t => t.IsAutoTranslated).HasDefaultValue(false).IsRequired();
        builder.Property(t => t.SourceHash).HasMaxLength(64);
    }
}

public sealed class HomeCardEventConfiguration : IEntityTypeConfiguration<HomeCardEvent>
{
    public void Configure(EntityTypeBuilder<HomeCardEvent> builder)
    {
        builder.ToTable("HomeCardEvents");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Kind).HasConversion<string>().HasMaxLength(12).IsRequired();
        builder.Property(e => e.ViewerHash).HasMaxLength(64).IsRequired();
        builder.Property(e => e.Language).HasMaxLength(2).IsRequired();
        builder.Property(e => e.Device).HasMaxLength(10).IsRequired();

        // The dedupe rule, enforced by the database: one impression and one click per viewer per card per day.
        builder.HasIndex(e => new { e.HomeCardId, e.Kind, e.ViewerHash, e.Day }).IsUnique().HasDatabaseName("UX_HomeCardEvents_Dedupe");
        builder.HasIndex(e => new { e.HomeCardId, e.OccurredAt }).HasDatabaseName("IX_HomeCardEvents_Card_Time");

        builder.HasOne<HomeCard>().WithMany().HasForeignKey(e => e.HomeCardId).OnDelete(DeleteBehavior.Restrict);
    }
}
