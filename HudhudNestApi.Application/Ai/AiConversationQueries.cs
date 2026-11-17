using MediatR;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Ai.Models;
using HudhudNestApi.Domain.Ai.Entities;

namespace HudhudNestApi.Application.Ai;

public sealed record GetAiStatusQuery : IRequest<AiStatusDto>;

public sealed class GetAiStatusQueryHandler : IRequestHandler<GetAiStatusQuery, AiStatusDto>
{
    private readonly IOptionsMonitor<HudhudAiOptions> _options;
    private readonly IChatModelProvider _model;

    public GetAiStatusQueryHandler(IOptionsMonitor<HudhudAiOptions> options, IChatModelProvider model)
    {
        _options = options;
        _model = model;
    }

    public Task<AiStatusDto> Handle(GetAiStatusQuery request, CancellationToken ct)
    {
        var o = _options.CurrentValue;
        return Task.FromResult(new AiStatusDto(o.Enabled, o.Enabled && o.GuestsEnabled, o.Enabled && _model.IsAvailable, o.MaxMessageCharacters));
    }
}

public sealed record GetAiUsageQuery(Guid? UserAccountId, string? GuestFingerprint) : IRequest<AiResult<AiUsageDto>>;

public sealed class GetAiUsageQueryHandler : IRequestHandler<GetAiUsageQuery, AiResult<AiUsageDto>>
{
    private readonly IOptionsMonitor<HudhudAiOptions> _options;
    private readonly AiQuota _quota;

    public GetAiUsageQueryHandler(IOptionsMonitor<HudhudAiOptions> options, AiQuota quota)
    {
        _options = options;
        _quota = quota;
    }

    public async Task<AiResult<AiUsageDto>> Handle(GetAiUsageQuery request, CancellationToken ct)
    {
        if (!_options.CurrentValue.Enabled) return AiResult<AiUsageDto>.Refuse(AiRefusal.Disabled);
        var isGuest = request.UserAccountId is null;
        var key = isGuest ? _quota.GuestKey(request.GuestFingerprint) : AiQuota.UserKey(request.UserAccountId!.Value);
        return AiResult<AiUsageDto>.Ok(await _quota.PeekAsync(key, isGuest, ct));
    }
}

public sealed record GetAiConversationsQuery(Guid UserAccountId, int Page) : IRequest<AiResult<IReadOnlyList<AiConversationSummaryDto>>>;

public sealed class GetAiConversationsQueryHandler : IRequestHandler<GetAiConversationsQuery, AiResult<IReadOnlyList<AiConversationSummaryDto>>>
{
    public const int PageSize = 20;

    private readonly IOptionsMonitor<HudhudAiOptions> _options;
    private readonly IAiConversationRepository _conversations;

    public GetAiConversationsQueryHandler(IOptionsMonitor<HudhudAiOptions> options, IAiConversationRepository conversations)
    {
        _options = options;
        _conversations = conversations;
    }

    public async Task<AiResult<IReadOnlyList<AiConversationSummaryDto>>> Handle(GetAiConversationsQuery request, CancellationToken ct)
    {
        if (!_options.CurrentValue.Enabled) return AiResult<IReadOnlyList<AiConversationSummaryDto>>.Refuse(AiRefusal.Disabled);
        var page = Math.Clamp(request.Page, 1, 50);
        var items = await _conversations.ListOwnedAsync(request.UserAccountId, page, PageSize, ct);
        return AiResult<IReadOnlyList<AiConversationSummaryDto>>.Ok(items.Select(AiConversationMapping.Summary).ToList());
    }
}

public sealed record GetAiConversationQuery(Guid UserAccountId, Guid ConversationId) : IRequest<AiResult<AiConversationDetailDto>>;

public sealed class GetAiConversationQueryHandler : IRequestHandler<GetAiConversationQuery, AiResult<AiConversationDetailDto>>
{
    /// <summary>Cards are reloaded only for the latest answers; older ones keep their text.</summary>
    private const int MessagesWithCards = 10;

    private readonly IOptionsMonitor<HudhudAiOptions> _options;
    private readonly IAiConversationRepository _conversations;
    private readonly IAiListingReader _listings;

    public GetAiConversationQueryHandler(IOptionsMonitor<HudhudAiOptions> options, IAiConversationRepository conversations, IAiListingReader listings)
    {
        _options = options;
        _conversations = conversations;
        _listings = listings;
    }

    public async Task<AiResult<AiConversationDetailDto>> Handle(GetAiConversationQuery request, CancellationToken ct)
    {
        if (!_options.CurrentValue.Enabled) return AiResult<AiConversationDetailDto>.Refuse(AiRefusal.Disabled);

        var conversation = await _conversations.GetOwnedAsync(request.ConversationId, request.UserAccountId, ct);
        if (conversation is null) return AiResult<AiConversationDetailDto>.Refuse(AiRefusal.NotFound);

        var messages = conversation.Messages.OrderBy(m => m.CreatedAt).ThenBy(m => m.Role).ToList();
        var payloads = messages.ToDictionary(m => m.Id, m => SendAiMessageCommandHandler.ReadPayload(m.PayloadJson));
        var recentAnswers = messages.Where(m => m.Role == AiMessageRole.Assistant).TakeLast(MessagesWithCards).Select(m => m.Id).ToHashSet();

        var ids = recentAnswers.SelectMany(id => payloads[id]?.Ids ?? []).Distinct().ToList();
        var listings = ids.Count == 0 ? new Dictionary<Guid, Listings.DTOs.PropertyDto>() : (await _listings.GetPublicAsync(ids, ct)).ToDictionary(l => l.Id);

        var dtos = messages.Select(m =>
        {
            var payload = payloads[m.Id];
            var cards = recentAnswers.Contains(m.Id) && payload is not null
                ? payload.Ids.Where(listings.ContainsKey).Select(id => AiCards.ToCard(listings[id], payload.Filter?.ListingType)).ToList()
                : new List<AiPropertyCard>();
            return new AiMessageDto(m.Id, m.Role == AiMessageRole.User ? "user" : "assistant", m.Content, m.CreatedAt, m.Rating, payload?.Filter, cards);
        }).ToList();

        return AiResult<AiConversationDetailDto>.Ok(new AiConversationDetailDto(AiConversationMapping.Summary(conversation), dtos));
    }
}

public sealed record DeleteAiConversationCommand(Guid UserAccountId, Guid ConversationId) : IRequest<AiRefusal>;

public sealed class DeleteAiConversationCommandHandler : IRequestHandler<DeleteAiConversationCommand, AiRefusal>
{
    private readonly IAiConversationRepository _conversations;

    public DeleteAiConversationCommandHandler(IAiConversationRepository conversations) => _conversations = conversations;

    // Deleting works even while the feature is switched off: a user must always be able to erase their data.
    public async Task<AiRefusal> Handle(DeleteAiConversationCommand request, CancellationToken ct)
        => await _conversations.DeleteOwnedAsync(request.ConversationId, request.UserAccountId, ct) ? AiRefusal.None : AiRefusal.NotFound;
}

public sealed record RateAiMessageCommand(Guid UserAccountId, Guid MessageId, short Rating) : IRequest<AiRefusal>;

public sealed class RateAiMessageCommandHandler : IRequestHandler<RateAiMessageCommand, AiRefusal>
{
    private readonly IAiConversationRepository _conversations;

    public RateAiMessageCommandHandler(IAiConversationRepository conversations) => _conversations = conversations;

    public async Task<AiRefusal> Handle(RateAiMessageCommand request, CancellationToken ct)
    {
        var message = await _conversations.GetOwnedMessageAsync(request.MessageId, request.UserAccountId, ct);
        if (message is null) return AiRefusal.NotFound;
        if (!message.TryRate(request.Rating)) return AiRefusal.Invalid;
        await _conversations.SaveChangesAsync(ct);
        return AiRefusal.None;
    }
}

internal static class AiConversationMapping
{
    public static AiConversationSummaryDto Summary(AiConversation c)
        => new(c.Id, c.Title, c.Language, c.MessageCount, c.LastMessageAt, c.ExpiresAt);
}
