using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Leads;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Domain.Site;
using HudhudNestApi.Domain.Users.Entities;

namespace HudhudNestApi.Infrastructure.Persistence.Configurations;

/// <summary>
/// The single main record of a buy/rent request. Deleting anything it points at is restricted, never cascaded, so a
/// request cannot vanish because a listing, place or account was removed.
/// </summary>
public sealed class PublicLeadConfiguration : IEntityTypeConfiguration<PublicLead>
{
    public void Configure(EntityTypeBuilder<PublicLead> builder)
    {
        builder.ToTable("PublicLeads", t =>
        {
            t.HasCheckConstraint("CK_PublicLeads_Budget", "(\"BudgetMin\" IS NULL OR \"BudgetMin\" >= 0) AND (\"BudgetMax\" IS NULL OR \"BudgetMax\" >= 0) AND (\"BudgetMin\" IS NULL OR \"BudgetMax\" IS NULL OR \"BudgetMin\" <= \"BudgetMax\")");
            t.HasCheckConstraint("CK_PublicLeads_Place", "\"GovernorateId\" IS NOT NULL OR \"PropertyId\" IS NOT NULL");
        });
        builder.HasKey(l => l.Id);

        builder.Property(l => l.ReferenceCode).HasMaxLength(16).IsRequired();
        builder.Property(l => l.Kind).HasConversion<string>().HasMaxLength(10).IsRequired();
        builder.Property(l => l.FullName).HasMaxLength(PublicLead.NameMaxLength).IsRequired();
        builder.Property(l => l.PhoneE164).HasMaxLength(20).IsRequired();
        builder.Property(l => l.PreferredContact).HasConversion<string>().HasMaxLength(10).IsRequired();
        builder.Property(l => l.Email).HasMaxLength(PublicLead.EmailMaxLength);
        builder.Property(l => l.ContactTime).HasConversion<string>().HasMaxLength(12).IsRequired();
        builder.Property(l => l.BudgetMin).HasPrecision(18, 2);
        builder.Property(l => l.BudgetMax).HasPrecision(18, 2);
        builder.Property(l => l.CurrencyCode).HasMaxLength(3);
        builder.Property(l => l.Details).HasMaxLength(PublicLead.DetailsMaxLength);
        builder.Property(l => l.Language).HasMaxLength(5).IsRequired();
        builder.Property(l => l.PrivacyPolicyVersion).HasMaxLength(64);
        builder.Property(l => l.IdempotencyKey).HasMaxLength(64).IsRequired();
        builder.Property(l => l.ClientKeyHash).HasMaxLength(64).IsRequired();
        builder.Property(l => l.TrackingCodeHash).HasMaxLength(64);
        builder.Property(l => l.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(l => l.LastEscalationOutcome).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.EscalationRounds).IsRequired().HasDefaultValue(0);
        builder.Property(l => l.ClosedReason).HasConversion<string>().HasMaxLength(20);
        builder.Property(l => l.CustomerOutcome).HasConversion<string>().HasMaxLength(24);
        builder.Property(l => l.ReopenCount).IsRequired().HasDefaultValue(0);
        // Open requests the grace-period job must close, and the open work list.
        builder.HasIndex(l => l.GraceEndsAt).HasFilter("\"GraceEndsAt\" IS NOT NULL AND \"ClosedAt\" IS NULL").HasDatabaseName("IX_PublicLeads_GraceEndsAt_Open");

        builder.HasOne<Governorate>().WithMany().HasForeignKey(l => l.GovernorateId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<District>().WithMany().HasForeignKey(l => l.DistrictId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Neighborhood>().WithMany().HasForeignKey(l => l.NeighborhoodId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Property>().WithMany().HasForeignKey(l => l.PropertyId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(l => l.UserId).OnDelete(DeleteBehavior.Restrict);

        // Reference and idempotency key are unique: a duplicate submit cannot make a second row even in a race.
        builder.HasIndex(l => l.ReferenceCode).IsUnique().HasDatabaseName("UX_PublicLeads_ReferenceCode");
        builder.HasIndex(l => l.IdempotencyKey).IsUnique().HasDatabaseName("UX_PublicLeads_IdempotencyKey");
        // Admin list: newest first, filtered by place / status / kind.
        builder.HasIndex(l => new { l.Status, l.CreatedAt }).HasDatabaseName("IX_PublicLeads_Status_CreatedAt");
        builder.HasIndex(l => new { l.GovernorateId, l.CreatedAt }).HasDatabaseName("IX_PublicLeads_GovernorateId_CreatedAt");
        builder.HasIndex(l => new { l.Kind, l.CreatedAt }).HasDatabaseName("IX_PublicLeads_Kind_CreatedAt");
        // Abuse and near-duplicate checks.
        builder.HasIndex(l => new { l.PhoneE164, l.CreatedAt }).HasDatabaseName("IX_PublicLeads_Phone_CreatedAt");
        builder.HasIndex(l => new { l.ClientKeyHash, l.CreatedAt }).HasDatabaseName("IX_PublicLeads_ClientKeyHash_CreatedAt");
        builder.HasIndex(l => l.PropertyId).HasDatabaseName("IX_PublicLeads_PropertyId");
        builder.HasIndex(l => l.UserId).HasDatabaseName("IX_PublicLeads_UserId");
        builder.HasIndex(l => l.DistrictId).HasDatabaseName("IX_PublicLeads_DistrictId");
        builder.HasIndex(l => l.NeighborhoodId).HasDatabaseName("IX_PublicLeads_NeighborhoodId");
    }
}

public sealed class LeadAssignmentConfiguration : IEntityTypeConfiguration<LeadAssignment>
{
    public void Configure(EntityTypeBuilder<LeadAssignment> builder)
    {
        builder.ToTable("LeadAssignments");
        builder.HasKey(a => a.Id);

        builder.Property<uint>("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsRowVersion();

        builder.Property(a => a.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(a => a.MatchLevel).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(a => a.LastOutcome).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(a => a.NotifyLastError).HasMaxLength(200);

        builder.HasOne<PublicLead>().WithMany().HasForeignKey(a => a.LeadId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Agency>().WithMany().HasForeignKey(a => a.AgencyId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(a => a.ViewedByUserId).OnDelete(DeleteBehavior.Restrict);

        // One assignment per office and lead: the main record is never copied and an office never gets it twice.
        builder.HasIndex(a => new { a.LeadId, a.AgencyId }).IsUnique().HasDatabaseName("UX_LeadAssignments_Lead_Agency");
        // The office inbox: its leads by status, newest first.
        builder.HasIndex(a => new { a.AgencyId, a.Status, a.CreatedAt }).HasDatabaseName("IX_LeadAssignments_Agency_Status_CreatedAt");
        // The retry sweep only looks at assignments still waiting for a notice.
        builder.HasIndex(a => a.CreatedAt).HasFilter("\"NotifiedAt\" IS NULL").HasDatabaseName("IX_LeadAssignments_Unnotified");
        builder.HasIndex(a => a.ViewedByUserId).HasDatabaseName("IX_LeadAssignments_ViewedByUserId");
    }
}

public sealed class LeadAssignmentNoteConfiguration : IEntityTypeConfiguration<LeadAssignmentNote>
{
    public void Configure(EntityTypeBuilder<LeadAssignmentNote> builder)
    {
        builder.ToTable("LeadAssignmentNotes");
        builder.HasKey(n => n.Id);
        builder.Property(n => n.Text).HasMaxLength(LeadAssignmentNote.TextMaxLength).IsRequired();
        builder.Property(n => n.Outcome).HasConversion<string>().HasMaxLength(20).IsRequired();

        builder.HasOne<LeadAssignment>().WithMany().HasForeignKey(n => n.AssignmentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(n => n.AuthorUserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(n => new { n.AssignmentId, n.CreatedAt }).HasDatabaseName("IX_LeadAssignmentNotes_Assignment_CreatedAt");
        builder.HasIndex(n => n.AuthorUserId).HasDatabaseName("IX_LeadAssignmentNotes_AuthorUserId");
    }
}

public sealed class LeadStatusEventConfiguration : IEntityTypeConfiguration<LeadStatusEvent>
{
    public void Configure(EntityTypeBuilder<LeadStatusEvent> builder)
    {
        builder.ToTable("LeadStatusEvents");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.FromStatus).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(e => e.ToStatus).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(e => e.Outcome).HasConversion<string>().HasMaxLength(20).IsRequired();

        builder.HasOne<LeadAssignment>().WithMany().HasForeignKey(e => e.AssignmentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(e => e.ActorUserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(e => new { e.AssignmentId, e.CreatedAt }).HasDatabaseName("IX_LeadStatusEvents_Assignment_CreatedAt");
        builder.HasIndex(e => e.ActorUserId).HasDatabaseName("IX_LeadStatusEvents_ActorUserId");
    }
}

public sealed class LeadLifecycleEventConfiguration : IEntityTypeConfiguration<LeadLifecycleEvent>
{
    public void Configure(EntityTypeBuilder<LeadLifecycleEvent> builder)
    {
        builder.ToTable("LeadLifecycleEvents");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.EventType).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(e => e.Source).HasConversion<string>().HasMaxLength(12).IsRequired();
        builder.Property(e => e.FromState).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(e => e.ToState).HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(e => e.Reason).HasMaxLength(LeadLifecycleEvent.ReasonMaxLength);

        builder.HasOne<PublicLead>().WithMany().HasForeignKey(e => e.LeadId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(e => e.ActorUserId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(e => new { e.LeadId, e.CreatedAt }).HasDatabaseName("IX_LeadLifecycleEvents_Lead_CreatedAt");
        builder.HasIndex(e => e.ActorUserId).HasDatabaseName("IX_LeadLifecycleEvents_ActorUserId");
    }
}

public sealed class AgencyCoverageAreaConfiguration : IEntityTypeConfiguration<AgencyCoverageArea>
{
    public void Configure(EntityTypeBuilder<AgencyCoverageArea> builder)
    {
        builder.ToTable("AgencyCoverageAreas");
        builder.HasKey(a => a.Id);

        builder.HasOne<Agency>().WithMany().HasForeignKey(a => a.AgencyId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Governorate>().WithMany().HasForeignKey(a => a.GovernorateId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<District>().WithMany().HasForeignKey(a => a.DistrictId).OnDelete(DeleteBehavior.Restrict);

        // Removing an area is a soft delete like everywhere else, so deleted rows are hidden from every query and do not
        // count for the unique indexes (the same area can be added again later).
        builder.HasQueryFilter(a => !a.IsDeleted);

        // The same area twice is meaningless; a null district is the whole governorate, so it needs its own filtered index.
        builder.HasIndex(a => new { a.AgencyId, a.GovernorateId, a.DistrictId }).IsUnique()
            .HasFilter("\"DistrictId\" IS NOT NULL AND NOT \"IsDeleted\"").HasDatabaseName("UX_AgencyCoverageAreas_Agency_Gov_District");
        builder.HasIndex(a => new { a.AgencyId, a.GovernorateId }).IsUnique()
            .HasFilter("\"DistrictId\" IS NULL AND NOT \"IsDeleted\"").HasDatabaseName("UX_AgencyCoverageAreas_Agency_Gov_Whole");
        builder.HasIndex(a => new { a.GovernorateId, a.DistrictId }).HasDatabaseName("IX_AgencyCoverageAreas_Gov_District");
        builder.HasIndex(a => a.DistrictId).HasDatabaseName("IX_AgencyCoverageAreas_DistrictId");
    }
}

public sealed class SiteSocialLinkConfiguration : IEntityTypeConfiguration<SiteSocialLink>
{
    public void Configure(EntityTypeBuilder<SiteSocialLink> builder)
    {
        builder.ToTable("SiteSocialLinks");
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Platform).HasConversion<string>().HasMaxLength(12).IsRequired();
        builder.Property(l => l.Url).HasMaxLength(SiteSocialLink.UrlMaxLength).IsRequired();

        // One row per platform.
        builder.HasIndex(l => l.Platform).IsUnique().HasDatabaseName("UX_SiteSocialLinks_Platform");
    }
}
