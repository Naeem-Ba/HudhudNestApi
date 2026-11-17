using HudhudNestApi.Application.Listings.DTOs;
using HudhudNestApi.Domain.Ai.Entities;

namespace HudhudNestApi.Application.Ai;

public interface IAiConversationRepository
{
    void Add(AiConversation conversation);

    /// <summary>The conversation only when <paramref name="userAccountId"/> owns it; messages included.</summary>
    Task<AiConversation?> GetOwnedAsync(Guid conversationId, Guid userAccountId, CancellationToken ct = default);

    Task<IReadOnlyList<AiConversation>> ListOwnedAsync(Guid userAccountId, int page, int pageSize, CancellationToken ct = default);

    /// <summary>True when a conversation of that owner was deleted.</summary>
    Task<bool> DeleteOwnedAsync(Guid conversationId, Guid userAccountId, CancellationToken ct = default);

    /// <summary>Removes every conversation of an account (account deletion). Returns the number removed.</summary>
    Task<int> DeleteAllForUserAsync(Guid userAccountId, CancellationToken ct = default);

    /// <summary>Removes conversations whose retention ended. Returns the number removed.</summary>
    Task<int> DeleteExpiredAsync(DateTime nowUtc, int batchSize, CancellationToken ct = default);

    /// <summary>The owner's assistant message, for rating.</summary>
    Task<AiMessage?> GetOwnedMessageAsync(Guid messageId, Guid userAccountId, CancellationToken ct = default);

    Task SaveChangesAsync(CancellationToken ct = default);
}

public interface IAiUsageStore
{
    /// <summary>
    /// Atomically adds one message to the subject's counter for <paramref name="day"/> only while it is below
    /// <paramref name="limit"/>; returns the new count, or null when the limit was already reached (nothing counted).
    /// </summary>
    Task<int?> TryIncrementAsync(string subjectKey, DateOnly day, int limit, CancellationToken ct = default);

    /// <summary>Messages of the subject from <paramref name="from"/> to <paramref name="to"/> inclusive.</summary>
    Task<int> CountAsync(string subjectKey, DateOnly from, DateOnly to, CancellationToken ct = default);

    Task<int> DeleteOlderThanAsync(DateOnly day, CancellationToken ct = default);
}

/// <summary>Public listing records by id, with the same visibility rule as the listing detail page.</summary>
public interface IAiListingReader
{
    Task<IReadOnlyList<PropertyDto>> GetPublicAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct = default);
}
