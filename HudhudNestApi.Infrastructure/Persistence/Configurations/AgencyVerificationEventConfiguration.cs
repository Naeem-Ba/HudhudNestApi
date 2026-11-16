using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using HudhudNestApi.Domain.Agencies.Entities;
using HudhudNestApi.Domain.Users.Entities;

namespace HudhudNestApi.Infrastructure.Persistence.Configurations;

public sealed class AgencyVerificationEventConfiguration : IEntityTypeConfiguration<AgencyVerificationEvent>
{
    public void Configure(EntityTypeBuilder<AgencyVerificationEvent> builder)
    {
        builder.ToTable("AgencyVerificationEvents");
        builder.HasKey(e => e.Id);

        builder.Property(e => e.FromStatus).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(e => e.ToStatus).HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(e => e.Reason).HasMaxLength(AgencyVerificationEvent.ReasonMaxLength).IsRequired();

        // History: Restrict on both sides, an office or an admin account is never hard-deleted quietly.
        builder.HasOne<Agency>()
            .WithMany()
            .HasForeignKey(e => e.AgencyId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<UserAccount>()
            .WithMany()
            .HasForeignKey(e => e.ActorUserId)
            .OnDelete(DeleteBehavior.Restrict);

        // The admin page reads one office's history, newest first.
        builder.HasIndex(e => new { e.AgencyId, e.CreatedAt })
            .HasDatabaseName("IX_AgencyVerificationEvents_AgencyId_CreatedAt");
    }
}
