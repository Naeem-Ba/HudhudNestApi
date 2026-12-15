using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Listings;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Listings.Enums;

namespace HudhudNestApi.Infrastructure.Persistence.Configurations;

public sealed class PropertyConfiguration : IEntityTypeConfiguration<Property>
{
    public void Configure(EntityTypeBuilder<Property> builder)
    {
        // Finding F4 (docs/DATABASE-PRODUCTION-READINESS.md): each column stays nullable --
        // Area is legitimately optional except for Land listings
        // (CreatePropertyCommandValidator.cs), and the three price columns are legitimately
        // null depending on ListingType -- so every constraint is "no NULL" read as "no
        // zero/negative placeholder", not literal column nullability. Declared here (not only
        // in the AddPropertyNumericConstraints migration's raw SQL) so the EF Core model and
        // the applied schema can never silently drift apart, matching the same pattern
        // PlanConfiguration.cs already uses for CK_Plans_ListingLimit_PositiveOrUnlimited.
        builder.ToTable("Properties", t =>
        {
            t.HasCheckConstraint("CK_Properties_Area_PositiveOrNull", "\"Area\" IS NULL OR \"Area\" > 0");
            t.HasCheckConstraint("CK_Properties_Rooms_PositiveOrNull", "\"Rooms\" IS NULL OR \"Rooms\" > 0");
            t.HasCheckConstraint("CK_Properties_ColdRent_PositiveOrNull", "\"ColdRent\" IS NULL OR \"ColdRent\" > 0");
            t.HasCheckConstraint("CK_Properties_WarmRent_PositiveOrNull", "\"WarmRent\" IS NULL OR \"WarmRent\" > 0");
            t.HasCheckConstraint("CK_Properties_PurchasePrice_PositiveOrNull", "\"PurchasePrice\" IS NULL OR \"PurchasePrice\" > 0");
        });

        builder.HasKey(p => p.Id);

        // Optimistic concurrency (RELEASE-BLOCKERS-AR.md B-9). Maps the Postgres system
        // column `xmin`, which every table already has — no new column, no data migration.
        // Two concurrent writers to the same row (an owner editing while B-6's advisory-lock
        // background sweep touches the same listing, or two browser tabs) now get one
        // winner and one DbUpdateConcurrencyException instead of a silent last-write-wins.
        // Scoped to Property only for now: it is the entity B-6's background jobs mutate
        // unattended; Agency can gain the same mapping later with no schema change.
        //
        // NpgsqlEntityTypeBuilderExtensions.UseXminAsConcurrencyToken() is obsolete in this
        // Npgsql version — this is its documented replacement.
        builder.Property<uint>("xmin")
            .HasColumnType("xid")
            .ValueGeneratedOnAddOrUpdate()
            .IsRowVersion();

        // -- Core ---------------------------------------------
        builder.Property(p => p.Title)
            .IsRequired()
            .HasMaxLength(200);   // Consistent with domain validation

        builder.Property(p => p.Description)
            .IsRequired()
            .HasMaxLength(5000);

        // -- Address ------------------------------------------
        builder.Property(p => p.Street)
            .HasMaxLength(300);

        builder.Property(p => p.City)
            .IsRequired()
            .HasMaxLength(150);

        builder.Property(p => p.Region)
            .HasMaxLength(150);

        // ISO 3166-1 alpha-2: fixed 2-char code
        builder.Property(p => p.CountryCode)
            .IsRequired()
            .HasMaxLength(2)
            .IsFixedLength()
            .HasDefaultValue("SY");

        builder.Property(p => p.PostalCode)
            .HasMaxLength(20);

        // Manual fallbacks for governorates/districts with no seeded
        // Districts/Neighborhoods rows — see Property.DistrictText's and
        // Property.NeighborhoodText's doc comments.
        builder.Property(p => p.DistrictText)
            .HasMaxLength(150);

        builder.Property(p => p.NeighborhoodText)
            .HasMaxLength(150);

        // -- Geo: decimal(9,6) gives precision to ~0.11m ------
        builder.Property(p => p.Latitude)
            .HasColumnType("decimal(9,6)");

        builder.Property(p => p.Longitude)
            .HasColumnType("decimal(9,6)");

        // -- Pricing ------------------------------------------
        // decimal(18,4) supports global currencies (JPY, SYP have no cents)
        builder.Property(p => p.ColdRent)
            .HasColumnType("decimal(18,4)");

        builder.Property(p => p.WarmRent)
            .HasColumnType("decimal(18,4)");

        builder.Property(p => p.PurchasePrice)
            .HasColumnType("decimal(18,4)");

        builder.Property(p => p.AdditionalCosts)
            .HasColumnType("decimal(18,4)");

        builder.Property(p => p.Deposit)
            .HasColumnType("decimal(18,4)");

        // ISO 4217: fixed 3-char code
        builder.Property(p => p.CurrencyCode)
            .IsRequired()
            .HasMaxLength(3)
            .IsFixedLength()
            .HasDefaultValue("SYP");

        // -- Administrative take-down (QA Phase 8, P8-D10) ----
        builder.Property(p => p.TakenDownReason)
            .HasMaxLength(Property.MaxTakeDownReasonLength);

        // Lets the admin screen list what is taken down without scanning the table.
        builder.HasIndex(p => p.TakenDownAt)
            .HasDatabaseName("IX_Properties_TakenDownAt")
            .HasFilter("\"TakenDownAt\" IS NOT NULL");

        builder.Property(p => p.IsPriceNegotiable)
            .IsRequired()
            .HasDefaultValue(false);

        // -- Physical -----------------------------------------
        builder.Property(p => p.Area)
            .HasColumnType("decimal(10,2)");

        // Area's unit. Default SquareMeter backfills every existing row to what
        // Area has always meant before this column existed — fully backward
        // compatible, no data migration needed beyond the column default.
        builder.Property(p => p.AreaUnit)
            .HasConversion<string>()
            .HasMaxLength(20)
            .HasDefaultValue(AreaUnit.SquareMeter);

        // -- تفاصيل الإيجار (Rent فقط) --------------------------
        builder.Property(p => p.RentalStartDate);
        builder.Property(p => p.RentalEndDate);

        // Nullable — a Sale listing has no rental duration, and "no value" must
        // mean exactly that rather than defaulting to a misleading duration.
        builder.Property(p => p.RentalDurationType)
            .HasConversion<string>()
            .HasMaxLength(20);

        // -- Enums: store as string for readability in DB ------
        // Changing enum order never corrupts data
        builder.Property(p => p.ListingType)
            .HasConversion<string>()
            .HasMaxLength(20);

        builder.Property(p => p.Status)
            .HasConversion<string>()
            .HasMaxLength(20)
            .HasDefaultValue(PropertyStatus.Available);

        builder.Property(p => p.Condition)
            .HasConversion<string>()
            .HasMaxLength(20);

        builder.Property(p => p.EnergyEfficiency)
            .HasConversion<string>()
            .HasMaxLength(20);

        builder.Property(p => p.HeatingType)
            .HasConversion<string>()
            .HasMaxLength(20);

        // -- Relationships -------------------------------------
        builder.Ignore(p => p.HidesExactLocationFromPublic);

        builder.HasOne(p => p.Owner)
            .WithMany()
            .HasForeignKey(p => p.OwnerId)
            .OnDelete(DeleteBehavior.Restrict);  // Don't cascade-delete listings on user delete

        builder.HasMany(p => p.Images)
            .WithOne(i => i.Property)
            .HasForeignKey(i => i.PropertyId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(p => p.Messages)
            .WithOne(m => m.Property)
            .HasForeignKey(m => m.PropertyId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(p => p.Favorites)
            .WithOne(f => f.Property)
            .HasForeignKey(f => f.PropertyId)
            .OnDelete(DeleteBehavior.Cascade);

        // -- Indexes ------------------------------------------
        // Most common search patterns:
        // Growth engine P8: map boxes filter on latitude first.
        builder.HasIndex(p => new { p.Latitude, p.Longitude })
            .HasDatabaseName("IX_Properties_Map_LatLng")
            .HasFilter("\"Latitude\" IS NOT NULL AND \"Longitude\" IS NOT NULL AND \"IsPublished\" AND NOT \"IsDeleted\"");
        builder.HasIndex(p => p.City);
        builder.HasIndex(p => p.OwnerId);
        builder.HasIndex(p => p.ListingType);
        builder.HasIndex(p => p.IsPublished);
        builder.HasIndex(p => p.IsDeleted);
        builder.HasIndex(p => p.CreatedAt);

        // ── الوضع القانوني ─────────────────────────────────────────────
        builder.Property(p => p.LegalStatus)
            .HasConversion<string>()
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(p => p.ZoningStatus)
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(p => p.LegalStatusNotes).HasMaxLength(1000);
        builder.Property(p => p.ZoningNotes).HasMaxLength(500);
        builder.Property(p => p.LegalDisputeNotes).HasMaxLength(1000);

        // ── التفاصيل الإضافية ──────────────────────────────────────────
        builder.Property(p => p.NearestLandmark).HasMaxLength(300);
        builder.Property(p => p.BuildingNumber).HasMaxLength(50);
        builder.Property(p => p.GoogleMapsUrl).HasMaxLength(1000);
        builder.Property(p => p.WaterSource).HasMaxLength(50);
        builder.Property(p => p.InternetType).HasMaxLength(50);
        builder.Property(p => p.ViewDescription).HasMaxLength(300);

        builder.Property(p => p.FurnishingStatus)
            .HasConversion<string>()
            .HasMaxLength(30)
            .HasDefaultValue(FurnishingStatus.Unfurnished);

        // ── العلاقات الجديدة ────────────────────────────────────────────
        builder.HasOne(p => p.Governorate)
            .WithMany(g => g.Properties)
            .HasForeignKey(p => p.GovernorateId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(p => p.District)
            .WithMany(d => d.Properties)
            .HasForeignKey(p => p.DistrictId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(p => p.Neighborhood)
            .WithMany(n => n.Properties)
            .HasForeignKey(p => p.NeighborhoodId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(p => p.Location)
            .WithMany()
            .HasForeignKey(p => p.LocationId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(p => p.LocationId)
            .HasFilter("\"LocationId\" IS NOT NULL");

        builder.HasOne(p => p.PropertyType)
            .WithMany(pt => pt.Properties)
            .HasForeignKey(p => p.PropertyTypeId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(p => p.Agent)
            .WithMany()
            .HasForeignKey(p => p.AgentId)
            .OnDelete(DeleteBehavior.SetNull);
        // ── الفهارس الجديدة ────────────────────────────────────────────
        builder.HasIndex(p => p.PropertyTypeId);
        builder.HasIndex(p => p.LegalStatus);
        builder.HasIndex(p => p.FurnishingStatus);
        builder.HasIndex(p => p.IsFeatured);
        builder.HasIndex(p => p.IsVerified);

        // The featured sweep looks for listings still flagged featured whose paid window has
        // already elapsed. Filtered to the flagged rows, which are a small minority of the
        // table — an unfiltered index here would be almost entirely `false`.
        builder.HasIndex(p => p.FeaturedUntil)
            .HasDatabaseName("IX_Properties_FeaturedUntil_Active")
            .HasFilter("\"IsFeatured\" = true");

        // Agency attribution. Nullable and null for every listing that exists today.
        builder.HasOne<Agency>()
            .WithMany()
            .HasForeignKey(p => p.AgencyId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(p => p.AgencyId)
            .HasDatabaseName("IX_Properties_AgencyId")
            .HasFilter("\"AgencyId\" IS NOT NULL");

        // Branch of the listing's office (P4). Branches are soft-deleted, so the row is normally never removed;
        // SetNull only covers a hard delete done by hand.
        builder.HasOne<AgencyBranch>()
            .WithMany()
            .HasForeignKey(p => p.AgencyBranchId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(p => p.AgencyBranchId)
            .HasDatabaseName("IX_Properties_AgencyBranchId")
            .HasFilter("\"AgencyBranchId\" IS NOT NULL");

        // Composite index للبحث في السوق السوري
        builder.HasIndex(p => new { p.GovernorateId, p.PropertyTypeId, p.Status, p.IsPublished })
            .HasDatabaseName("IX_Properties_Syrian_Search");

        // Composite index for the most common filtered search
        builder.HasIndex(p => new { p.CountryCode, p.City, p.Status, p.IsPublished, p.IsDeleted })
            .HasDatabaseName("IX_Properties_Search");

        // Phase-0 "freshness" feature — supports a future background job that finds
        // published listings not confirmed available in the last N days.
        builder.HasIndex(p => p.LastConfirmedAvailableAt);

        // Drives all three phases of ListingExpiryHostedService, each of which filters on
        // Status plus an ExpiresAt range. Status leads because it is the more selective of
        // the two once the bulk of rows settle into Available/Expired, and because the
        // delete phase filters Status equality before the date range.
        builder.HasIndex(p => new { p.Status, p.ExpiresAt })
            .HasDatabaseName("IX_Properties_Status_ExpiresAt");

        // The warning phase looks for listings that have no warning stamp yet. A filtered
        // index keeps this to the rows that can still match instead of the whole table —
        // every listing already warned drops out of the index entirely.
        builder.HasIndex(p => p.ExpiresAt)
            .HasDatabaseName("IX_Properties_ExpiresAt_PendingWarning")
            .HasFilter("\"ExpiryWarningSentAt\" IS NULL");

        // Lets the public list COUNT(*) (GetPropertiesListQuery -> PropertyRepository.GetPagedAsync)
        // run as an index-only scan. Every unfiltered list request counts exactly this predicate
        // (not deleted, published, not expired), and without it the count read the whole
        // table, about 11 MB for 25,000 rows. With it: 1,464 buffers down to 23, 13 ms to 2.3 ms
        // (min of 8, same data), 184 kB of storage. ExpiresAt is the only column the predicate
        // still needs; the filter makes the index skip deleted/unpublished rows entirely. Index-only
        // depends on the visibility map being current, which autovacuum maintains.
        // Filtered counts (city, rooms, ...) still read the table: their columns are not in this index.
        // Named-index overload: a second index on the same property set must be keyed by name,
        // otherwise EF folds it into the PendingWarning index above.
        builder.HasIndex(p => p.ExpiresAt, "IX_Properties_Visible_ExpiresAt")
            .HasFilter("NOT \"IsDeleted\" AND \"IsPublished\"");

        // The same index-only count, again. IX_Properties_Visible_ExpiresAt above stopped serving
        // it when "on the market" began to require Status IN (Available, Reserved) (2026-10-14):
        // Status is not in that index, so the count went back to reading the whole table
        // (112 MB at 100,000 listings: 30 to 40 ms alone, over 200 ms with 20 requests at once,
        // QA Phase 18 D16 follow-up). This one carries the whole predicate: the filter holds the
        // fixed part of the rule, ExpiresAt is the key for the "not expired" part, and the two
        // featured columns are included so the list can count featured listings in the same
        // pass. 3.1 MB at 100,000 rows; 10 to 14 ms alone (index-only scan).
        // The list count and the featured count are the only readers; filtered counts (city,
        // rooms, ...) still read the table.
        builder.HasIndex(p => p.ExpiresAt, "IX_Properties_PublicList_Count")
            .IncludeProperties(p => new { p.IsFeatured, p.FeaturedUntil })
            .HasFilter("NOT \"IsDeleted\" AND \"IsPublished\" AND \"Status\" IN ('Available', 'Reserved')");

        // Keyword search column (QA Phase 7, P7-D05): the title, description, street, landmark and place names with
        // Arabic spelling variants folded together, maintained by PostgreSQL so no write path can
        // forget it. SearchTextNormalizer.ToSqlExpression and SearchTextNormalizer.Normalize are
        // the two halves of the same rule. The GIN trigram index serving it is created by the
        // migration SQL (the model does not describe operator classes), like the City/Region ones.
        builder.Property(p => p.SearchText)
            .HasComputedColumnSql(
                SearchTextNormalizer.ToSqlExpression(
                    "\"Title\"", "\"Description\"", "\"Street\"", "\"NearestLandmark\"", "\"City\"", "\"Region\"", "\"DistrictText\"", "\"NeighborhoodText\""),
                stored: true);

        // Closed-deal bookkeeping: the photo compression sweep reads exactly the closed deals that
        // have not been compressed yet, so index only those.
        builder.HasIndex(p => p.ClosedAt)
            .HasDatabaseName("IX_Properties_ClosedAt_PendingCompaction")
            .HasFilter("\"ClosedAt\" IS NOT NULL AND \"ImagesCompactedAt\" IS NULL");
    }
}
