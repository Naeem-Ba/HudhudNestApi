using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Lookups.Entities;

namespace HudhudNestApi.Infrastructure.Persistence.Configurations;

/// <summary>
/// Office branches. The PostGIS column "GeoLocation" (generated from Latitude/Longitude) and its GiST index are
/// created by the migration SQL and are not part of the model, exactly like Properties.GeoLocation: only the
/// nearby search reads them, through raw SQL.
/// </summary>
public sealed class AgencyBranchConfiguration : IEntityTypeConfiguration<AgencyBranch>
{
    public void Configure(EntityTypeBuilder<AgencyBranch> builder)
    {
        builder.ToTable("AgencyBranches");
        builder.HasKey(b => b.Id);

        builder.Property(b => b.Name).HasMaxLength(AgencyBranch.NameMaxLength).IsRequired();
        builder.Property(b => b.Address).HasMaxLength(AgencyBranch.AddressMaxLength);
        builder.Property(b => b.ContactPhone).HasMaxLength(AgencyBranch.PhoneMaxLength);
        builder.Property(b => b.Latitude).HasColumnType("decimal(9,6)");
        builder.Property(b => b.Longitude).HasColumnType("decimal(9,6)");

        // A branch belongs to its office for good; the office is never hard-deleted while branches exist.
        builder.HasOne<Agency>()
            .WithMany()
            .HasForeignKey(b => b.AgencyId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Governorate>().WithMany().HasForeignKey(b => b.GovernorateId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<District>().WithMany().HasForeignKey(b => b.DistrictId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Neighborhood>().WithMany().HasForeignKey(b => b.NeighborhoodId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(b => b.AgencyId)
            .HasDatabaseName("IX_AgencyBranches_AgencyId")
            .HasFilter("NOT \"IsDeleted\"");

        // At most one main branch per office. (AgencyId, IsMain) rather than AgencyId alone: EF keeps one index per
        // column set, and AgencyId alone is the lookup index above.
        builder.HasIndex(b => new { b.AgencyId, b.IsMain })
            .HasDatabaseName("UX_AgencyBranches_AgencyId_Main")
            .IsUnique()
            .HasFilter("\"IsMain\" AND NOT \"IsDeleted\"");

        // Place filters and facets of the directory match an office by any of its branches too.
        builder.HasIndex(b => b.GovernorateId).HasDatabaseName("IX_AgencyBranches_GovernorateId").HasFilter("NOT \"IsDeleted\"");
        builder.HasIndex(b => b.DistrictId).HasDatabaseName("IX_AgencyBranches_DistrictId").HasFilter("NOT \"IsDeleted\"");
        builder.HasIndex(b => b.NeighborhoodId).HasDatabaseName("IX_AgencyBranches_NeighborhoodId").HasFilter("NOT \"IsDeleted\"");

        builder.HasQueryFilter(b => !b.IsDeleted);
    }
}
