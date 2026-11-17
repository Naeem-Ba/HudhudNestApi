using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using HudhudNestApi.Domain.Ai.Entities;
using HudhudNestApi.Domain.Users.Entities;

namespace HudhudNestApi.Infrastructure.Persistence.Configurations;

public sealed class AiConversationConfiguration : IEntityTypeConfiguration<AiConversation>
{
    public void Configure(EntityTypeBuilder<AiConversation> builder)
    {
        builder.ToTable("AiConversations", t =>
            t.HasCheckConstraint("CK_AiConversations_MessageCount_NonNegative", "\"MessageCount\" >= 0"));
        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id).ValueGeneratedNever();
        builder.Property(c => c.Title).HasMaxLength(AiConversation.MaxTitleLength);
        builder.Property(c => c.Language).IsRequired().HasMaxLength(5);

        // Deleting an account deletes its conversations.
        builder.HasOne<UserAccount>().WithMany().HasForeignKey(c => c.UserAccountId).OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(c => c.Messages).WithOne().HasForeignKey(m => m.ConversationId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(c => c.Messages).HasField("_messages").UsePropertyAccessMode(PropertyAccessMode.Field);

        // "My conversations, newest first" and the retention sweep.
        builder.HasIndex(c => new { c.UserAccountId, c.LastMessageAt });
        builder.HasIndex(c => c.ExpiresAt);
    }
}

public sealed class AiMessageConfiguration : IEntityTypeConfiguration<AiMessage>
{
    public void Configure(EntityTypeBuilder<AiMessage> builder)
    {
        builder.ToTable("AiMessages", t =>
            t.HasCheckConstraint("CK_AiMessages_Rating", "\"Rating\" IS NULL OR \"Rating\" IN (-1, 1)"));
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.Role).HasConversion<short>();
        builder.Property(m => m.Status).HasConversion<short>();
        builder.Property(m => m.Content).IsRequired().HasMaxLength(AiMessage.MaxContentLength);
        builder.Property(m => m.PayloadJson).HasMaxLength(AiMessage.MaxPayloadLength);

        builder.HasIndex(m => new { m.ConversationId, m.CreatedAt });
        // A retried request with the same client id is answered once.
        builder.HasIndex(m => new { m.ConversationId, m.ClientMessageId })
            .IsUnique()
            .HasFilter("\"ClientMessageId\" IS NOT NULL");
    }
}

public sealed class AiUsageDayConfiguration : IEntityTypeConfiguration<AiUsageDay>
{
    public void Configure(EntityTypeBuilder<AiUsageDay> builder)
    {
        builder.ToTable("AiUsageDays", t =>
            t.HasCheckConstraint("CK_AiUsageDays_Messages_NonNegative", "\"Messages\" >= 0"));
        builder.HasKey(u => new { u.SubjectKey, u.Day });
        builder.Property(u => u.SubjectKey).HasMaxLength(AiUsageDay.MaxSubjectKeyLength);
        // No FK: guest subjects have no account, and a counter must not block an account delete.
        builder.HasIndex(u => u.Day);
    }
}
