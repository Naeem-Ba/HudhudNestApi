using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using HudhudNestApi.Domain.Services.Entities;
using HudhudNestApi.Domain.Users.Entities;

namespace HudhudNestApi.Infrastructure.Persistence.Configurations;

public sealed class ServiceReviewReportConfiguration : IEntityTypeConfiguration<ServiceReviewReport>
{
    public void Configure(EntityTypeBuilder<ServiceReviewReport> builder)
    {
        builder.ToTable("ServiceReviewReports");
        builder.HasKey(r => r.Id);

        builder.Property(r => r.Reason).IsRequired().HasConversion<int>();
        builder.Property(r => r.Note).HasMaxLength(500);
        builder.Property(r => r.ResolutionNote).HasMaxLength(500);
        builder.Property(r => r.Status).HasConversion<string>().HasMaxLength(20).IsRequired();

        builder.HasOne<ServiceReview>()
            .WithMany()
            .HasForeignKey(r => r.ServiceReviewId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<UserAccount>()
            .WithMany()
            .HasForeignKey(r => r.ReporterId)
            .OnDelete(DeleteBehavior.Restrict);

        // One report per reporter per review.
        builder.HasIndex(r => new { r.ServiceReviewId, r.ReporterId })
            .IsUnique()
            .HasDatabaseName("IX_ServiceReviewReports_Review_Reporter")
            .HasFilter("\"IsDeleted\" = false");

        builder.HasIndex(r => new { r.Status, r.CreatedAt });

        builder.HasQueryFilter(r => !r.IsDeleted);
    }
}
