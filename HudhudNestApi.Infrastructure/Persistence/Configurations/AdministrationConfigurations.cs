using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using HudhudNestApi.Domain.Administration.Entities;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Listings.Entities;
using HudhudNestApi.Domain.Lookups.Entities;
using HudhudNestApi.Domain.Services.Entities;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Domain.Users.Entities;

namespace HudhudNestApi.Infrastructure.Persistence.Configurations;

/// <summary>
/// Regional administration tables. Every foreign key is Restrict: nothing here may disappear because something else
/// was deleted. Constraint names are part of the contract (UnitOfWork maps two of them to 409 codes).
/// </summary>
public static class AdministrationSchema
{
    public const string DecisionNumberSequence = "AdministrativeDecisionNumberSeq";
    public const string ActivePerGovernorateIndex = "IX_AdministrativeAssignments_ActivePrimaryPerGovernorate";
    public const string OpenPerUserIndex = "IX_AdministrativeAssignments_OpenPerUser";
    public const string OpenAccessRequestIndex = "IX_AdministrativeAccessRequests_OpenPerAssignment";
    public const string IdempotencyIndex = "IX_AdministrativeDecisions_Idempotency";
    public const string OverridesIndex = "IX_AdministrativeDecisions_Overrides";

    internal const string OneTarget =
        "num_nonnulls(\"PropertyId\", \"ShortStayListingId\", \"AgencyId\", \"ServiceProviderId\") = 1";

    internal static readonly string[] Targets = ["PropertyId", "ShortStayListingId", "AgencyId", "ServiceProviderId"];

    internal static void HasTargets<T>(EntityTypeBuilder<T> builder) where T : class
    {
        builder.HasOne<Property>().WithMany().HasForeignKey("PropertyId").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ShortStayListing>().WithMany().HasForeignKey("ShortStayListingId").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Agency>().WithMany().HasForeignKey("AgencyId").OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ServiceProvider>().WithMany().HasForeignKey("ServiceProviderId").OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class AdministrativeAssignmentConfiguration : IEntityTypeConfiguration<AdministrativeAssignment>
{
    public void Configure(EntityTypeBuilder<AdministrativeAssignment> builder)
    {
        builder.ToTable("AdministrativeAssignments", t =>
        {
            t.HasCheckConstraint("CK_AdminAssign_Status", "\"Status\" IN ('Pending', 'Active', 'Suspended', 'Revoked', 'Replaced')");
            t.HasCheckConstraint("CK_AdminAssign_Active", "\"Status\" <> 'Active' OR \"ActivatedAt\" IS NOT NULL");
            t.HasCheckConstraint("CK_AdminAssign_Ended", "(\"Status\" IN ('Revoked', 'Replaced')) = (\"EndedAt\" IS NOT NULL)");
            t.HasCheckConstraint("CK_AdminAssign_Repl", "\"Status\" <> 'Replaced' OR \"ReplacedByAssignmentId\" IS NOT NULL");
            t.HasCheckConstraint("CK_AdminAssign_Self", "\"AssignedByUserId\" <> \"UserId\"");
            t.HasCheckConstraint("CK_AdminAssign_Interests", "\"DetectedInterests\" IS NULL OR \"InterestsAcknowledged\"");
        });
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property<uint>("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsRowVersion();
        builder.Property(a => a.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(a => a.EndReasonCode).HasMaxLength(AdministrativeAssignment.MaxReasonCodeLength);
        builder.Property(a => a.DetectedInterests).HasMaxLength(200);
        builder.Ignore(a => a.IsOpen);

        builder.HasOne<UserAccount>().WithMany().HasForeignKey(a => a.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Governorate>().WithMany().HasForeignKey(a => a.GovernorateId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AdministrativeAssignment>().WithMany().HasForeignKey(a => a.ReplacedByAssignmentId).OnDelete(DeleteBehavior.Restrict);

        // One active administrator per governorate. This is the guarantee, not the check in C#.
        builder.HasIndex(a => a.GovernorateId, AdministrationSchema.ActivePerGovernorateIndex)
            .IsUnique().HasFilter("\"Status\" = 'Active'");
        // One open assignment per person: one administrator, one governorate.
        builder.HasIndex(a => a.UserId, AdministrationSchema.OpenPerUserIndex)
            .IsUnique().HasFilter("\"Status\" IN ('Pending', 'Active', 'Suspended')");
        builder.HasIndex(a => new { a.GovernorateId, a.CreatedAt }).HasDatabaseName("IX_AdministrativeAssignments_History");
    }
}

public sealed class AdministrativeDecisionConfiguration : IEntityTypeConfiguration<AdministrativeDecision>
{
    public void Configure(EntityTypeBuilder<AdministrativeDecision> builder)
    {
        builder.ToTable("AdministrativeDecisions", t =>
        {
            t.HasCheckConstraint("CK_AdminDecision_Role", "\"ActorRole\" IN ('Admin', 'ProvinceAdmin', 'System')");
            t.HasCheckConstraint("CK_AdminDecision_ProvinceActor",
                "\"ActorRole\" <> 'ProvinceAdmin' OR (\"ActorAssignmentId\" IS NOT NULL AND \"ScopeGovernorateId\" IS NOT NULL)");
            // Second line of defence for the geographic scope: a decision outside it cannot be stored, so the whole
            // transaction rolls back. IS NOT NULL is needed because a comparison with NULL alone passes a CHECK.
            t.HasCheckConstraint("CK_AdminDecision_ProvinceScope",
                "\"ActorRole\" <> 'ProvinceAdmin' OR (\"ResourceGovernorateId\" IS NOT NULL AND \"ResourceGovernorateId\" = \"ScopeGovernorateId\")");
            t.HasCheckConstraint("CK_AdminDecision_Idempotency", "(\"IdempotencyKey\" IS NULL) = (\"RequestHash\" IS NULL)");
        });
        builder.HasKey(d => d.Id);
        builder.Property(d => d.Id).ValueGeneratedNever();
        builder.Property(d => d.Number).HasDefaultValueSql($"nextval('\"{AdministrationSchema.DecisionNumberSequence}\"')").ValueGeneratedOnAdd();
        builder.HasIndex(d => d.Number).IsUnique();
        builder.Ignore(d => d.ReferenceNumber);

        builder.Property(d => d.ActorRole).HasMaxLength(20).IsRequired();
        builder.Property(d => d.Action).HasMaxLength(64).IsRequired();
        builder.Property(d => d.ResourceType).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(d => d.PreviousState).HasColumnType("jsonb").IsRequired();
        builder.Property(d => d.NewState).HasColumnType("jsonb").IsRequired();
        builder.Property(d => d.ReasonCode).HasMaxLength(40).IsRequired();
        builder.Property(d => d.CorrelationId).HasMaxLength(128).IsRequired();
        builder.Property(d => d.Source).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(d => d.RequestHash).HasMaxLength(64);

        builder.HasOne<AdministrativeAssignment>().WithMany().HasForeignKey(d => d.ActorAssignmentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Governorate>().WithMany().HasForeignKey(d => d.ScopeGovernorateId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AdministrativeDecision>().WithMany().HasForeignKey(d => d.OverridesDecisionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ModerationCase>().WithMany().HasForeignKey(d => d.CaseId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(d => d.OverridesDecisionId, AdministrationSchema.OverridesIndex)
            .IsUnique().HasFilter("\"OverridesDecisionId\" IS NOT NULL");
        builder.HasIndex(d => new { d.ActorUserId, d.IdempotencyKey }, AdministrationSchema.IdempotencyIndex)
            .IsUnique().HasFilter("\"IdempotencyKey\" IS NOT NULL");
        builder.HasIndex(d => new { d.ScopeGovernorateId, d.OccurredAt }).HasDatabaseName("IX_AdministrativeDecisions_Scope");
        builder.HasIndex(d => new { d.ResourceType, d.ResourceId, d.OccurredAt }).HasDatabaseName("IX_AdministrativeDecisions_Resource");
    }
}

public sealed class AdministrativeDecisionReasonConfiguration : IEntityTypeConfiguration<AdministrativeDecisionReason>
{
    public void Configure(EntityTypeBuilder<AdministrativeDecisionReason> builder)
    {
        builder.ToTable("AdministrativeDecisionReasons");
        builder.HasKey(r => r.DecisionId);
        builder.Property(r => r.DecisionId).ValueGeneratedNever();
        builder.Property(r => r.ReasonText).HasMaxLength(AdministrativeDecisionReason.MaxLength);
        builder.HasOne<AdministrativeDecision>().WithOne().HasForeignKey<AdministrativeDecisionReason>(r => r.DecisionId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class AdministrativeRestrictionConfiguration : IEntityTypeConfiguration<AdministrativeRestriction>
{
    public void Configure(EntityTypeBuilder<AdministrativeRestriction> builder)
    {
        builder.ToTable("AdministrativeRestrictions", t =>
        {
            t.HasCheckConstraint("CK_AdminRestriction_OneTarget", AdministrationSchema.OneTarget);
            // Only the system may restrict without a decision; IsLegacy marks rows copied from older take-downs.
            t.HasCheckConstraint("CK_AdminRestriction_Decision",
                "\"Authority\" = 'System' OR \"ImposedByDecisionId\" IS NOT NULL OR \"IsLegacy\"");
        });
        // The owner's "I hid it meanwhile" and an administrator's lift at the same moment: the later one reads again.
        builder.Property<uint>("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsRowVersion();
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.Kind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(r => r.Authority).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(r => r.ReasonCode).HasMaxLength(40).IsRequired();
        builder.Ignore(r => r.IsActive);
        AdministrationSchema.HasTargets(builder);
        builder.HasOne<AdministrativeDecision>().WithMany().HasForeignKey(r => r.ImposedByDecisionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AdministrativeDecision>().WithMany().HasForeignKey(r => r.LiftedByDecisionId).OnDelete(DeleteBehavior.Restrict);

        // One active restriction per resource and authority: provincial, central and system ones can coexist. The
        // reason code is part of the key because the system has two independent rules (plan ended, account disabled).
        foreach (var target in AdministrationSchema.Targets)
            builder.HasIndex([target, "Authority", "ReasonCode"], $"IX_AdministrativeRestrictions_Active_{target}")
                .IsUnique().HasFilter($"\"{target}\" IS NOT NULL AND \"LiftedAt\" IS NULL AND \"Authority\" = 'System'");
        foreach (var target in AdministrationSchema.Targets)
            builder.HasIndex([target, "Authority"], $"IX_AdministrativeRestrictions_ActiveHuman_{target}")
                .IsUnique().HasFilter($"\"{target}\" IS NOT NULL AND \"LiftedAt\" IS NULL AND \"Authority\" <> 'System'");
    }
}

public sealed class JurisdictionChangeConfiguration : IEntityTypeConfiguration<JurisdictionChange>
{
    public void Configure(EntityTypeBuilder<JurisdictionChange> builder)
    {
        builder.ToTable("JurisdictionChanges", t => t.HasCheckConstraint("CK_JurisdictionChange_OneTarget", AdministrationSchema.OneTarget));
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.ActorKind).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(c => c.ReasonCode).HasMaxLength(40).IsRequired();
        AdministrationSchema.HasTargets(builder);
        builder.HasOne<AdministrativeDecision>().WithMany().HasForeignKey(c => c.DecisionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Governorate>().WithMany().HasForeignKey(c => c.FromGovernorateId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Governorate>().WithMany().HasForeignKey(c => c.ToGovernorateId).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class ConflictOfInterestReferralConfiguration : IEntityTypeConfiguration<ConflictOfInterestReferral>
{
    public void Configure(EntityTypeBuilder<ConflictOfInterestReferral> builder)
    {
        builder.ToTable("ConflictOfInterestReferrals");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property<uint>("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsRowVersion();
        builder.Property(r => r.ResourceType).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(r => r.Origin).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(r => r.AttemptedAction).HasMaxLength(64);
        builder.HasOne<AdministrativeAssignment>().WithMany().HasForeignKey(r => r.AssignmentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AdministrativeDecision>().WithMany().HasForeignKey(r => r.ResolvedDecisionId).OnDelete(DeleteBehavior.Restrict);
        // A repeated attempt adds nothing: one open referral per person and resource.
        builder.HasIndex(r => new { r.UserId, r.ResourceType, r.ResourceId }, "IX_ConflictOfInterestReferrals_OpenPerPerson")
            .IsUnique().HasFilter("\"Status\" = 'Open'");
        builder.HasIndex(r => new { r.Status, r.CreatedAt }).HasDatabaseName("IX_ConflictOfInterestReferrals_Queue");
    }
}

public sealed class ModerationCaseConfiguration : IEntityTypeConfiguration<ModerationCase>
{
    public void Configure(EntityTypeBuilder<ModerationCase> builder)
    {
        builder.ToTable("ModerationCases", t => t.HasCheckConstraint("CK_ModerationCase_OneTarget", AdministrationSchema.OneTarget));
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property<uint>("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsRowVersion();
        builder.Property(c => c.Trigger).HasMaxLength(40).IsRequired();
        builder.Property(c => c.Status).HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(c => c.CentralReason).HasMaxLength(40);
        builder.Property(c => c.RiskTier).HasConversion<short>().IsRequired();
        builder.Property(c => c.RiskSignals).HasColumnType("jsonb").IsRequired();
        builder.Property(c => c.RulesVersion).HasMaxLength(20).IsRequired();
        builder.Ignore(c => c.IsOpen);
        builder.Ignore(c => c.Target);
        AdministrationSchema.HasTargets(builder);
        // No navigation from the case to its decision as a foreign key: the decision already points at the case, and
        // two keys in a circle would force two saves for one decision.
        foreach (var target in AdministrationSchema.Targets)
            builder.HasIndex([target], $"IX_ModerationCases_OpenPer_{target}")
                .IsUnique().HasFilter($"\"{target}\" IS NOT NULL AND \"Status\" IN ('Open', 'InReview', 'Referred')");
        builder.HasIndex(c => new { c.Status, c.RiskTier, c.DueAt }).HasDatabaseName("IX_ModerationCases_Queue");
    }
}

public sealed class AdministrativeAccessRequestConfiguration : IEntityTypeConfiguration<AdministrativeAccessRequest>
{
    public void Configure(EntityTypeBuilder<AdministrativeAccessRequest> builder)
    {
        builder.ToTable("AdministrativeAccessRequests", t =>
        {
            t.HasCheckConstraint("CK_AccessRequest_Status", "\"Status\" IN ('AwaitingSecondApproval', 'Approved', 'Completed', 'Cancelled')");
            // Two different people, neither of them the person who gets access. The code checks it too; this holds alone.
            t.HasCheckConstraint("CK_AccessRequest_TwoPeople",
                "\"OpenedByUserId\" <> \"UserId\" AND (\"ApprovedByUserId\" IS NULL OR (\"ApprovedByUserId\" <> \"OpenedByUserId\" AND \"ApprovedByUserId\" <> \"UserId\"))");
            t.HasCheckConstraint("CK_AccessRequest_Permit",
                "\"Status\" NOT IN ('Approved', 'Completed') OR (\"ApprovedByUserId\" IS NOT NULL AND \"ApprovedAt\" IS NOT NULL AND \"PermitHash\" IS NOT NULL AND \"PermitExpiresAt\" IS NOT NULL)");
            t.HasCheckConstraint("CK_AccessRequest_Ended", "(\"Status\" IN ('Completed', 'Cancelled')) = (\"EndedAt\" IS NOT NULL)");
        });
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property<uint>("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsRowVersion();
        builder.Property(r => r.Kind).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(r => r.Channel).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(r => r.FirstMethod).HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(r => r.SecondMethod).HasConversion<string>().HasMaxLength(24);
        builder.Property(r => r.FirstReference).HasMaxLength(AdministrativeAccessRequest.MaxReferenceLength).IsRequired();
        builder.Property(r => r.SecondReference).HasMaxLength(AdministrativeAccessRequest.MaxReferenceLength);
        builder.Property(r => r.PermitHash).HasMaxLength(64);
        builder.Property(r => r.EndReasonCode).HasMaxLength(AdministrativeAssignment.MaxReasonCodeLength);
        builder.Ignore(r => r.IsOpen);

        builder.HasOne<AdministrativeAssignment>().WithMany().HasForeignKey(r => r.AssignmentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<AdministrativeAssignment>().WithMany().HasForeignKey(r => r.ReplacesAssignmentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(r => r.AssignmentId, AdministrationSchema.OpenAccessRequestIndex)
            .IsUnique().HasFilter("\"Status\" IN ('AwaitingSecondApproval', 'Approved')");
        builder.HasIndex(r => new { r.Status, r.OpenedAt }).HasDatabaseName("IX_AdministrativeAccessRequests_Queue");
    }
}
