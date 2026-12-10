using HudhudNestApi.Domain.Listings.Translations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HudhudNestApi.Infrastructure.Persistence.Configurations;

public sealed class ListingTranslationConfiguration : IEntityTypeConfiguration<ListingTranslation>
{
    public void Configure(EntityTypeBuilder<ListingTranslation> builder)
    {
        builder.ToTable("ListingTranslations", t =>
        {
            t.HasCheckConstraint("CK_ListingTranslations_Field", "\"Field\" IN (1, 2, 3)");
            t.HasCheckConstraint("CK_ListingTranslations_Status", "\"Status\" IN (1, 2, 3, 4)");
            t.HasCheckConstraint("CK_ListingTranslations_TargetLanguage", "\"TargetLanguage\" IN ('ar', 'de', 'en', 'tr')");
            t.HasCheckConstraint(
                "CK_ListingTranslations_ExactlyOneListing",
                "(\"PropertyId\" IS NOT NULL AND \"ShortStayListingId\" IS NULL) OR (\"PropertyId\" IS NULL AND \"ShortStayListingId\" IS NOT NULL)");
            t.HasCheckConstraint("CK_ListingTranslations_QualityStatus", "\"QualityStatus\" IS NULL OR \"QualityStatus\" IN (1, 2, 3, 4)");
            t.HasCheckConstraint("CK_ListingTranslations_SourceHash", "char_length(\"SourceHash\") = 64");
            // A successful translation is never empty; nothing else may carry text.
            t.HasCheckConstraint(
                "CK_ListingTranslations_CompletedHasText",
                "(\"Status\" = 2 AND \"TranslatedText\" IS NOT NULL AND char_length(btrim(\"TranslatedText\")) > 0) OR (\"Status\" <> 2 AND \"TranslatedText\" IS NULL)");
        });

        builder.HasKey(t => t.Id);

        builder.Property(t => t.Field).HasConversion<int>();
        builder.Property(t => t.Status).HasConversion<int>();
        builder.Property(t => t.TargetLanguage).IsRequired().HasMaxLength(2);
        builder.Property(t => t.SourceLanguage).HasMaxLength(8);
        builder.Property(t => t.SourceHash).IsRequired().HasMaxLength(64);
        builder.Property(t => t.Provider).IsRequired().HasMaxLength(32);
        builder.Property(t => t.LastError).HasMaxLength(32);
        builder.Property(t => t.TranslatedText);
        builder.Property(t => t.QualityDetails).HasColumnType("jsonb");

        // Rows the guardian flagged (partial / needs review / failed), for the review queue and the dashboard. Partial index: tiny.
        builder.HasIndex(t => t.QualityStatus)
            .HasDatabaseName("IX_ListingTranslations_QualityStatus_Flagged")
            .HasFilter("\"QualityStatus\" IN (2, 3, 4)");

        // One row per (listing, field, language): concurrent requests contend on this key, which is what
        // makes claiming atomic across instances (INSERT ... ON CONFLICT). One partial index per listing kind.
        builder.HasIndex(t => new { t.PropertyId, t.Field, t.TargetLanguage })
            .IsUnique()
            .HasFilter("\"PropertyId\" IS NOT NULL");
        builder.HasIndex(t => new { t.ShortStayListingId, t.Field, t.TargetLanguage })
            .IsUnique()
            .HasFilter("\"ShortStayListingId\" IS NOT NULL");

        // Translations are derived data: a permanent delete of the listing removes them in the same statement.
        builder.HasOne(t => t.Property)
            .WithMany()
            .HasForeignKey(t => t.PropertyId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(t => t.ShortStayListing)
            .WithMany()
            .HasForeignKey(t => t.ShortStayListingId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class TranslationMonthlyUsageConfiguration : IEntityTypeConfiguration<TranslationMonthlyUsage>
{
    public void Configure(EntityTypeBuilder<TranslationMonthlyUsage> builder)
    {
        builder.ToTable("TranslationMonthlyUsages", t =>
            t.HasCheckConstraint("CK_TranslationMonthlyUsages_Characters", "\"Characters\" >= 0"));
        builder.HasKey(u => u.Month);
        builder.Property(u => u.Month).HasMaxLength(7);
    }
}
