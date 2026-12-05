using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Domain.Users.Entities;

namespace HudhudNestApi.Infrastructure.Persistence.Configurations;

/// <summary>Current Founding Office state: one row per office (unique AgencyId), so two active states are impossible.</summary>
public sealed class FoundingOfficeBadgeConfiguration : IEntityTypeConfiguration<FoundingOfficeBadge>
{
    public void Configure(EntityTypeBuilder<FoundingOfficeBadge> builder)
    {
        builder.ToTable("FoundingOfficeBadges");
        builder.HasKey(b => b.Id);

        builder.Property<uint>("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsRowVersion();

        builder.Property(b => b.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(b => b.RevocationReason).HasMaxLength(FoundingOfficeEvent.ReasonMaxLength);

        builder.HasOne<Agency>().WithMany().HasForeignKey(b => b.AgencyId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(b => b.GrantedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(b => b.RevokedByUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Governorate>().WithMany().HasForeignKey(b => b.GrantedGovernorateId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(b => b.AgencyId).IsUnique().HasDatabaseName("UX_FoundingOfficeBadges_AgencyId");
        // The admin table: filter by status, newest grant first.
        builder.HasIndex(b => new { b.Status, b.GrantedAt }).HasDatabaseName("IX_FoundingOfficeBadges_Status_GrantedAt");
    }
}

/// <summary>Append-only history. Restrict everywhere: nothing it points at can be hard-deleted quietly.</summary>
public sealed class FoundingOfficeEventConfiguration : IEntityTypeConfiguration<FoundingOfficeEvent>
{
    public void Configure(EntityTypeBuilder<FoundingOfficeEvent> builder)
    {
        builder.ToTable("FoundingOfficeEvents");
        builder.HasKey(e => e.Id);

        builder.Property(e => e.Type).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(e => e.OfficeNameAtTime).HasMaxLength(200).IsRequired();
        builder.Property(e => e.Reason).HasMaxLength(FoundingOfficeEvent.ReasonMaxLength);

        builder.HasOne<Agency>().WithMany().HasForeignKey(e => e.AgencyId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(e => e.ActorUserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Governorate>().WithMany().HasForeignKey(e => e.GovernorateIdAtTime).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<District>().WithMany().HasForeignKey(e => e.DistrictIdAtTime).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(e => new { e.AgencyId, e.CreatedAt }).HasDatabaseName("IX_FoundingOfficeEvents_AgencyId_CreatedAt");
        builder.HasIndex(e => new { e.Type, e.CreatedAt }).HasDatabaseName("IX_FoundingOfficeEvents_Type_CreatedAt");
        builder.HasIndex(e => new { e.Type, e.GovernorateIdAtTime }).HasDatabaseName("IX_FoundingOfficeEvents_Type_GovernorateIdAtTime");
    }
}

public sealed class FoundingOfficeRegionalTargetConfiguration : IEntityTypeConfiguration<FoundingOfficeRegionalTarget>
{
    public void Configure(EntityTypeBuilder<FoundingOfficeRegionalTarget> builder)
    {
        builder.ToTable("FoundingOfficeRegionalTargets", t =>
            t.HasCheckConstraint("CK_FoundingOfficeRegionalTargets_TargetCount", "\"TargetCount\" IS NULL OR \"TargetCount\" >= 1"));
        builder.HasKey(t => t.Id);

        builder.Property<uint>("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsRowVersion();

        builder.HasOne<Governorate>().WithMany().HasForeignKey(t => t.GovernorateId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(t => t.UpdatedByUserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(t => t.GovernorateId).IsUnique().HasDatabaseName("UX_FoundingOfficeRegionalTargets_GovernorateId");
    }
}
