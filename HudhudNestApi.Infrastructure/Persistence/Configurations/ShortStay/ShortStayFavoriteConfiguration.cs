using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using HudhudNestApi.Domain.ShortStay.Entities;

namespace HudhudNestApi.Infrastructure.Persistence.Configurations.ShortStay;

public sealed class ShortStayFavoriteConfiguration : IEntityTypeConfiguration<ShortStayFavorite>
{
    public void Configure(EntityTypeBuilder<ShortStayFavorite> builder)
    {
        builder.ToTable("ShortStayFavorites");

        builder.HasKey(f => new { f.UserId, f.ShortStayListingId });

        builder.HasOne(f => f.User)
            .WithMany()
            .HasForeignKey(f => f.UserId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(f => f.ShortStayListing)
            .WithMany()
            .HasForeignKey(f => f.ShortStayListingId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(f => f.ShortStayListingId);
    }
}
