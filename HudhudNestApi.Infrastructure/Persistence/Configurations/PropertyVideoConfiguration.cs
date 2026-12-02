using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using HudhudNestApi.Domain.Listings.Entities;

namespace HudhudNestApi.Infrastructure.Persistence.Configurations;

public sealed class PropertyVideoConfiguration : IEntityTypeConfiguration<PropertyVideo>
{
    public void Configure(EntityTypeBuilder<PropertyVideo> builder)
    {
        builder.ToTable("PropertyVideos");
        builder.HasKey(v => v.Id);

        builder.Property(v => v.PublicId).IsRequired().HasMaxLength(500);
        builder.Property(v => v.Url).HasMaxLength(2048);
        builder.Property(v => v.PosterUrl).HasMaxLength(2048);
        builder.Property(v => v.Format).HasMaxLength(20);
        builder.Property(v => v.VideoCodec).HasMaxLength(40);
        builder.Property(v => v.AudioCodec).HasMaxLength(40);
        builder.Property(v => v.Status).HasConversion<string>().HasMaxLength(20);

        builder.HasOne(v => v.Property)
            .WithMany(p => p.Videos)
            .HasForeignKey(v => v.PropertyId)
            .OnDelete(DeleteBehavior.Cascade);

        // One video per listing, decided by the database and not only by the code: a second Ready row cannot exist,
        // even from two requests at once. A Pending replacement may sit beside it until it is verified.
        builder.HasIndex(v => v.PropertyId)
            .IsUnique()
            .HasFilter("\"Status\" = 'Ready'")
            .HasDatabaseName("IX_PropertyVideos_OneReadyPerProperty");

        builder.HasIndex(v => v.PropertyId).HasDatabaseName("IX_PropertyVideos_PropertyId");

        // The clean-up sweep reads old Pending rows only.
        builder.HasIndex(v => v.CreatedAt)
            .HasFilter("\"Status\" = 'Pending'")
            .HasDatabaseName("IX_PropertyVideos_Pending_CreatedAt");
    }
}
