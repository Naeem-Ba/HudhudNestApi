using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Users.Entities;

namespace HudhudNestApi.Infrastructure.Persistence.Configurations;

public sealed class ExtraListingRequestConfiguration : IEntityTypeConfiguration<ExtraListingRequest>
{
    public void Configure(EntityTypeBuilder<ExtraListingRequest> builder)
    {
        builder.ToTable("ExtraListingRequests", t =>
        {
            t.HasCheckConstraint("CK_ExtraListingRequests_Amount", "\"AmountUsd\" > 0");
            t.HasCheckConstraint("CK_ExtraListingRequests_Status", "\"Status\" IN (0, 1, 2, 3)");
        });

        builder.HasKey(r => r.Id);

        builder.Property(r => r.AmountUsd).HasColumnType("numeric(18,2)").IsRequired();
        builder.Property(r => r.Status).IsRequired();
        builder.Property(r => r.ResolutionNote).HasMaxLength(1000);

        builder.HasOne<UserAccount>()
            .WithMany()
            .HasForeignKey(r => r.UserId)
            .OnDelete(DeleteBehavior.Restrict);

        // The administrator's queue is the primary read path: Pending rows, oldest first.
        builder.HasIndex(r => new { r.Status, r.CreatedAt });

        // At most one outstanding request per user (filtered to Pending); the request handler's per-user advisory lock
        // is what actually serialises the race this backstops.
        builder.HasIndex(r => r.UserId)
            .IsUnique()
            .HasDatabaseName("IX_ExtraListingRequests_UserId_Pending")
            .HasFilter("\"Status\" = 0");

        // Finds an owner's unspent (Approved) permissions when they create a listing.
        // (A second HasIndex on UserId alone would silently replace the unique one above, so this one is composite.)
        builder.HasIndex(r => new { r.UserId, r.Status })
            .HasDatabaseName("IX_ExtraListingRequests_UserId_Approved")
            .HasFilter("\"Status\" = 1");

        builder.HasQueryFilter(r => !r.IsDeleted);
    }
}
