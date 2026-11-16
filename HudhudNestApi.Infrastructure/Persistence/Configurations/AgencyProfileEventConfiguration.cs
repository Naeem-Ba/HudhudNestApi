using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using HudhudNestApi.Domain.Agencies.Entities;

namespace HudhudNestApi.Infrastructure.Persistence.Configurations;

public sealed class AgencyProfileEventConfiguration : IEntityTypeConfiguration<AgencyProfileEvent>
{
    public void Configure(EntityTypeBuilder<AgencyProfileEvent> builder)
    {
        builder.ToTable("AgencyProfileEvents");
        builder.HasKey(e => e.Id);

        builder.Property(e => e.Type).IsRequired().HasConversion<string>().HasMaxLength(16);
        builder.Property(e => e.Channel).IsRequired().HasConversion<string>().HasMaxLength(16);
        builder.Property(e => e.Source).IsRequired().HasConversion<string>().HasMaxLength(16);
        builder.Property(e => e.ViewerKeyHash).IsRequired().HasMaxLength(AgencyProfileEvent.ViewerKeyHashLength);

        // No FK, like ListingViewEvents: a ledger row must not block or be cascaded by office deletes;
        // rows age out by retention.

        // The dedupe key. Channel is never null ("None"), so the unique index really dedupes.
        builder.HasIndex(e => new { e.AgencyId, e.Type, e.Channel, e.ViewerKeyHash, e.Bucket })
            .IsUnique()
            .HasDatabaseName("UX_AgencyProfileEvents_Dedupe");

        // Stats: unique visitors of one office in a window.
        builder.HasIndex(e => new { e.AgencyId, e.OccurredAt })
            .HasDatabaseName("IX_AgencyProfileEvents_Agency_OccurredAt");

        // Retention sweep.
        builder.HasIndex(e => e.OccurredAt)
            .HasDatabaseName("IX_AgencyProfileEvents_OccurredAt");
    }
}

public sealed class AgencyProfileDailyStatConfiguration : IEntityTypeConfiguration<AgencyProfileDailyStat>
{
    public void Configure(EntityTypeBuilder<AgencyProfileDailyStat> builder)
    {
        builder.ToTable("AgencyProfileDailyStats");
        builder.HasKey(s => new { s.AgencyId, s.Day, s.Type, s.Channel, s.Source });

        builder.Property(s => s.Type).IsRequired().HasConversion<string>().HasMaxLength(16);
        builder.Property(s => s.Channel).IsRequired().HasConversion<string>().HasMaxLength(16);
        builder.Property(s => s.Source).IsRequired().HasConversion<string>().HasMaxLength(16);
        builder.Property(s => s.Count).IsRequired();
    }
}
