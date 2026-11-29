using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using HudhudNestApi.Domain.ShortStay.Entities;
using HudhudNestApi.Domain.Users.Entities;

namespace HudhudNestApi.Infrastructure.Persistence.Configurations.ShortStay;

public sealed class BookingMessageConfiguration : IEntityTypeConfiguration<BookingMessage>
{
    public void Configure(EntityTypeBuilder<BookingMessage> builder)
    {
        builder.ToTable("ShortStayBookingMessages");
        builder.HasKey(m => m.Id);

        builder.Property(m => m.Body).IsRequired().HasMaxLength(BookingMessage.MaxBodyLength);

        // Bookings are soft-deleted only, so a thread never outlives its booking by accident; Restrict keeps it that way.
        builder.HasOne<Booking>()
            .WithMany()
            .HasForeignKey(m => m.BookingId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<UserAccount>()
            .WithMany()
            .HasForeignKey(m => m.SenderUserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<UserAccount>()
            .WithMany()
            .HasForeignKey(m => m.ReceiverUserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(m => new { m.BookingId, m.CreatedAt });
        // "How many unread messages do I have": filtered on the unread rows only.
        builder.HasIndex(m => new { m.ReceiverUserId, m.BookingId }).HasFilter("\"ReadAt\" IS NULL");
    }
}
