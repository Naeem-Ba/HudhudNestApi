using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using HudhudNestApi.Domain.Lookups.Entities;

namespace HudhudNestApi.Infrastructure.Persistence.Configurations;

public sealed class LocationConfiguration : IEntityTypeConfiguration<Location>
{
    public void Configure(EntityTypeBuilder<Location> builder)
    {
        builder.ToTable("Locations", t =>
        {
            t.HasCheckConstraint("CK_Locations_NotOwnParent", "\"ParentLocationId\" IS NULL OR \"ParentLocationId\" <> \"Id\"");
            t.HasCheckConstraint("CK_Locations_CountryHasNoParent", "(\"Type\" = 'Country') = (\"ParentLocationId\" IS NULL)");
            t.HasCheckConstraint("CK_Locations_Latitude", "\"Latitude\" IS NULL OR \"Latitude\" BETWEEN -90 AND 90");
            t.HasCheckConstraint("CK_Locations_Longitude", "\"Longitude\" IS NULL OR \"Longitude\" BETWEEN -180 AND 180");
            t.HasCheckConstraint("CK_Locations_ConfidenceScore", "\"ConfidenceScore\" IS NULL OR \"ConfidenceScore\" BETWEEN 0 AND 1");
        });
        builder.HasKey(l => l.Id);

        builder.Property(l => l.CountryCode).IsRequired().HasMaxLength(2).IsFixedLength();
        builder.Property(l => l.Type).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.Path).IsRequired().HasMaxLength(400);
        builder.Property(l => l.OfficialName).IsRequired().HasMaxLength(200);
        builder.Property(l => l.NameAr).IsRequired().HasMaxLength(200);
        builder.Property(l => l.NameEn).IsRequired().HasMaxLength(200);
        builder.Property(l => l.NameDe).HasMaxLength(200);
        builder.Property(l => l.NameTr).HasMaxLength(200);
        builder.Property(l => l.NormalizedKey).IsRequired().HasMaxLength(250);
        builder.Property(l => l.SearchText).IsRequired().HasMaxLength(1000);
        builder.Property(l => l.Latitude).HasPrecision(9, 6);
        builder.Property(l => l.Longitude).HasPrecision(9, 6);
        builder.Property(l => l.Source).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.ExternalProvider).HasMaxLength(30);
        builder.Property(l => l.ExternalPlaceId).HasMaxLength(100);
        builder.Property(l => l.SourceLicense).HasMaxLength(60);
        builder.Property(l => l.VerificationStatus).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.ApprovalStatus).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.ConfidenceScore).HasPrecision(4, 3);
        builder.Property(l => l.ApprovalReason).HasMaxLength(500);

        builder.HasOne(l => l.Parent)
            .WithMany()
            .HasForeignKey(l => l.ParentLocationId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Location>()
            .WithMany()
            .HasForeignKey(l => l.MergedIntoLocationId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<LocationImportBatch>()
            .WithMany()
            .HasForeignKey(l => l.ImportBatchId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Governorate>()
            .WithMany()
            .HasForeignKey(l => l.LegacyGovernorateId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<District>()
            .WithMany()
            .HasForeignKey(l => l.LegacyDistrictId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Neighborhood>()
            .WithMany()
            .HasForeignKey(l => l.LegacyNeighborhoodId)
            .OnDelete(DeleteBehavior.Restrict);

        // One catalog row per old row, so the two models cannot drift into duplicates.
        builder.HasIndex(l => l.LegacyGovernorateId).IsUnique().HasFilter("\"LegacyGovernorateId\" IS NOT NULL");
        builder.HasIndex(l => l.LegacyDistrictId).IsUnique().HasFilter("\"LegacyDistrictId\" IS NOT NULL");
        builder.HasIndex(l => l.LegacyNeighborhoodId).IsUnique().HasFilter("\"LegacyNeighborhoodId\" IS NOT NULL");

        // Same name, same level, same parent: one live row. Archived and rejected rows do not count.
        builder.HasIndex(l => new { l.ParentLocationId, l.Type, l.NormalizedKey })
            .IsUnique()
            .HasDatabaseName("UX_Locations_Parent_Type_Key")
            .HasFilter("NOT \"IsArchived\" AND \"ApprovalStatus\" <> 'Rejected'");

        // One row per external place (the same provider place cannot be stored twice).
        builder.HasIndex(l => new { l.ExternalProvider, l.ExternalPlaceId })
            .IsUnique()
            .HasDatabaseName("UX_Locations_External")
            .HasFilter("\"ExternalPlaceId\" IS NOT NULL AND NOT \"IsArchived\"");

        builder.HasIndex(l => new { l.ParentLocationId, l.Type, l.SortOrder });
        builder.HasIndex(l => l.Path).HasDatabaseName("IX_Locations_Path").HasAnnotation("Npgsql:IndexOperators", new[] { "text_pattern_ops" });
        builder.HasIndex(l => l.ApprovalStatus);
        builder.HasIndex(l => l.ImportBatchId).HasFilter("\"ImportBatchId\" IS NOT NULL");
        builder.HasIndex(l => l.MergedIntoLocationId).HasFilter("\"MergedIntoLocationId\" IS NOT NULL");
        // The trigram index on SearchText is created in the migration (the model cannot describe gin_trgm_ops).
        builder.HasIndex(l => new { l.CountryCode, l.Type });
    }
}

public sealed class LocationAliasConfiguration : IEntityTypeConfiguration<LocationAlias>
{
    public void Configure(EntityTypeBuilder<LocationAlias> builder)
    {
        builder.ToTable("LocationAliases");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Name).IsRequired().HasMaxLength(200);
        builder.Property(a => a.NormalizedName).IsRequired().HasMaxLength(250);
        builder.Property(a => a.Language).HasMaxLength(5);
        builder.Property(a => a.Kind).HasConversion<string>().HasMaxLength(30);
        builder.Property(a => a.Source).HasConversion<string>().HasMaxLength(20);

        builder.HasOne(a => a.Location)
            .WithMany(l => l.Aliases)
            .HasForeignKey(a => a.LocationId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(a => new { a.LocationId, a.NormalizedName }).IsUnique();
        builder.HasIndex(a => a.NormalizedName);
    }
}

public sealed class LocationChangeConfiguration : IEntityTypeConfiguration<LocationChange>
{
    public void Configure(EntityTypeBuilder<LocationChange> builder)
    {
        builder.ToTable("LocationChanges");
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Action).IsRequired().HasMaxLength(40);
        builder.Property(c => c.Reason).HasMaxLength(500);
        builder.Property(c => c.BeforeJson).HasColumnType("jsonb");
        builder.Property(c => c.AfterJson).HasColumnType("jsonb");

        builder.HasOne<Location>()
            .WithMany()
            .HasForeignKey(c => c.LocationId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(c => new { c.LocationId, c.At });
        builder.HasIndex(c => c.At);
    }
}

public sealed class LocationRequestConfiguration : IEntityTypeConfiguration<LocationRequest>
{
    public void Configure(EntityTypeBuilder<LocationRequest> builder)
    {
        builder.ToTable("LocationRequests");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Type).HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.Source).HasConversion<string>().HasMaxLength(20);
        builder.Property(r => r.ProposedName).IsRequired().HasMaxLength(200);
        builder.Property(r => r.ProposedNameAr).HasMaxLength(200);
        builder.Property(r => r.ProposedNameEn).HasMaxLength(200);
        builder.Property(r => r.ProposedNameDe).HasMaxLength(200);
        builder.Property(r => r.Latitude).HasPrecision(9, 6);
        builder.Property(r => r.Longitude).HasPrecision(9, 6);
        builder.Property(r => r.ExternalProvider).HasMaxLength(30);
        builder.Property(r => r.ExternalPlaceId).HasMaxLength(100);
        builder.Property(r => r.ConfidenceScore).HasPrecision(4, 3);
        builder.Property(r => r.DecisionCode).HasMaxLength(40);
        builder.Property(r => r.DecisionReason).HasMaxLength(500);
        builder.Property(r => r.ReviewNotes).HasMaxLength(500);
        builder.Property(r => r.ValidationJson).HasColumnType("jsonb");

        builder.HasOne<Location>().WithMany().HasForeignKey(r => r.ParentLocationId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Location>().WithMany().HasForeignKey(r => r.ResultingLocationId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<Location>().WithMany().HasForeignKey(r => r.DuplicateOfLocationId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne<HudhudNestApi.Domain.Users.Entities.UserAccount>().WithMany().HasForeignKey(r => r.SubmittedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<HudhudNestApi.Domain.Listings.Entities.Property>().WithMany().HasForeignKey(r => r.PropertyId).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(r => new { r.Status, r.CreatedAt });
        builder.HasIndex(r => new { r.SubmittedByUserId, r.CreatedAt });
        builder.HasIndex(r => new { r.ParentLocationId, r.Type, r.Status });
    }
}

public sealed class LocationImportBatchConfiguration : IEntityTypeConfiguration<LocationImportBatch>
{
    public void Configure(EntityTypeBuilder<LocationImportBatch> builder)
    {
        builder.ToTable("LocationImportBatches");
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Name).IsRequired().HasMaxLength(150);
        builder.Property(b => b.Source).IsRequired().HasMaxLength(100);
        builder.Property(b => b.License).HasMaxLength(100);
        builder.Property(b => b.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(b => b.ErrorsJson).HasColumnType("jsonb");
        builder.HasIndex(b => b.CreatedAt);
    }
}

public sealed class LocationPolicySettingsConfiguration : IEntityTypeConfiguration<LocationPolicySettings>
{
    public void Configure(EntityTypeBuilder<LocationPolicySettings> builder)
    {
        builder.ToTable("LocationPolicySettings", t =>
        {
            t.HasCheckConstraint("CK_LocationPolicySettings_SingleRow", "\"Id\" = 1");
            t.HasCheckConstraint("CK_LocationPolicySettings_Score", "\"StreetAutoApprovalMinScore\" BETWEEN 0 AND 1");
            t.HasCheckConstraint("CK_LocationPolicySettings_Fuzzy", "\"FuzzyDuplicateThreshold\" BETWEEN 0 AND 1");
            t.HasCheckConstraint("CK_LocationPolicySettings_PerUser", "\"MaxAutoApprovalsPerUserPerDay\" BETWEEN 0 AND 1000");
        });
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).ValueGeneratedNever();
        builder.Property(s => s.StreetAutoApprovalMinScore).HasPrecision(4, 3);
        builder.Property(s => s.FuzzyDuplicateThreshold).HasPrecision(4, 3);
        builder.HasData(new LocationPolicySettings { Id = 1, UpdatedAt = new DateTime(2026, 11, 9, 0, 0, 0, DateTimeKind.Utc) });
    }
}
