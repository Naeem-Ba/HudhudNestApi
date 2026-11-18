using Microsoft.EntityFrameworkCore;
using HudhudNestApi.Application.Ai;
using HudhudNestApi.Domain.Ai.Entities;
using HudhudNestApi.Infrastructure.Persistence;

namespace HudhudNestApi.Infrastructure.Ai;

/// <summary>Every read, rating and delete is filtered by the owning account: another user's id answers "not found".</summary>
public sealed class AiConversationRepository : IAiConversationRepository
{
    private readonly AppDbContext _db;

    public AiConversationRepository(AppDbContext db) => _db = db;

    public void Add(AiConversation conversation) => _db.AiConversations.Add(conversation);

    public Task<AiConversation?> GetOwnedAsync(Guid conversationId, Guid userAccountId, CancellationToken ct = default)
        => _db.AiConversations
            .Include(c => c.Messages)
            .FirstOrDefaultAsync(c => c.Id == conversationId && c.UserAccountId == userAccountId, ct);

    public async Task<IReadOnlyList<AiConversation>> ListOwnedAsync(Guid userAccountId, int page, int pageSize, CancellationToken ct = default)
        => await _db.AiConversations.AsNoTracking()
            .Where(c => c.UserAccountId == userAccountId)
            .OrderByDescending(c => c.LastMessageAt)
            .ThenBy(c => c.Id)
            .Skip((Math.Max(1, page) - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

    public async Task<bool> DeleteOwnedAsync(Guid conversationId, Guid userAccountId, CancellationToken ct = default)
        => await _db.AiConversations
            .Where(c => c.Id == conversationId && c.UserAccountId == userAccountId)
            .ExecuteDeleteAsync(ct) > 0;

    public Task<int> DeleteAllForUserAsync(Guid userAccountId, CancellationToken ct = default)
        => _db.AiConversations.Where(c => c.UserAccountId == userAccountId).ExecuteDeleteAsync(ct);

    public async Task<int> DeleteExpiredAsync(DateTime nowUtc, int batchSize, CancellationToken ct = default)
    {
        var ids = await _db.AiConversations.AsNoTracking()
            .Where(c => c.ExpiresAt <= nowUtc)
            .OrderBy(c => c.ExpiresAt)
            .Select(c => c.Id)
            .Take(batchSize)
            .ToListAsync(ct);
        if (ids.Count == 0)
            return 0;
        return await _db.AiConversations.Where(c => ids.Contains(c.Id)).ExecuteDeleteAsync(ct);
    }

    public Task<AiMessage?> GetOwnedMessageAsync(Guid messageId, Guid userAccountId, CancellationToken ct = default)
        => _db.AiMessages
            .Where(m => m.Id == messageId
                        && m.Role == AiMessageRole.Assistant
                        && _db.AiConversations.Any(c => c.Id == m.ConversationId && c.UserAccountId == userAccountId))
            .FirstOrDefaultAsync(ct);

    public Task SaveChangesAsync(CancellationToken ct = default) => _db.SaveChangesAsync(ct);
}
