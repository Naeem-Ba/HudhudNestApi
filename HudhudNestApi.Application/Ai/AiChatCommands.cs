using System.Text.Json;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Ai.Intent;
using HudhudNestApi.Application.Ai.Models;
using HudhudNestApi.Application.Ai.Search;
using HudhudNestApi.Application.Common.Observability;
using HudhudNestApi.Application.Listings.DTOs;
using HudhudNestApi.Application.Listings.Queries.GetPropertiesList;
using HudhudNestApi.Application.Listings.Queries.GetPropertyById;
using HudhudNestApi.Domain.Ai.Entities;
using HudhudNestApi.Domain.Users.Constants;

namespace HudhudNestApi.Application.Ai;

/// <summary>
/// One message to Hudhud AI. <see cref="UserAccountId"/> null means a guest: nothing is stored, the previous filter
/// (if any) comes from the client and is re-validated. <see cref="CompareIds"/> asks for a comparison of 2–4
/// published listings instead of a search.
/// </summary>
public sealed record SendAiMessageCommand(
    Guid? UserAccountId,
    Guid? ConversationId,
    string Text,
    string? UiLanguage,
    Guid? ClientMessageId,
    IReadOnlyList<Guid>? CompareIds,
    AiUnderstoodFilter? PreviousFilter,
    string? GuestFingerprint) : IRequest<AiResult<AiChatResponse>>;

public sealed class SendAiMessageCommandValidator : AbstractValidator<SendAiMessageCommand>
{
    public const int AbsoluteMaxCharacters = 4000;

    public SendAiMessageCommandValidator()
    {
        RuleFor(x => x.Text).NotNull().MaximumLength(AbsoluteMaxCharacters);
        RuleFor(x => x.Text).NotEmpty().When(x => x.CompareIds is not { Count: > 0 });
        RuleFor(x => x.CompareIds!.Count).InclusiveBetween(2, 4).When(x => x.CompareIds is { Count: > 0 })
            .OverridePropertyName("CompareIds");
        RuleFor(x => x.ConversationId).Null().When(x => x.UserAccountId is null)
            .WithMessage("Guests have no stored conversations.");
    }
}

internal sealed record AiMessagePayload(string Kind, AiUnderstoodFilter? Filter, IReadOnlyList<Guid> Ids, int? Total);

public sealed class SendAiMessageCommandHandler : IRequestHandler<SendAiMessageCommand, AiResult<AiChatResponse>>
{
    internal static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    private readonly IOptionsMonitor<HudhudAiOptions> _options;
    private readonly AiIntentResolver _intents;
    private readonly AiSearchPlanner _planner;
    private readonly AiQuota _quota;
    private readonly IAiConversationRepository _conversations;
    private readonly ISender _sender;
    private readonly TimeProvider _clock;

    public SendAiMessageCommandHandler(
        IOptionsMonitor<HudhudAiOptions> options,
        AiIntentResolver intents,
        AiSearchPlanner planner,
        AiQuota quota,
        IAiConversationRepository conversations,
        ISender sender,
        TimeProvider clock)
    {
        _options = options;
        _intents = intents;
        _planner = planner;
        _quota = quota;
        _conversations = conversations;
        _sender = sender;
        _clock = clock;
    }

    public async Task<AiResult<AiChatResponse>> Handle(SendAiMessageCommand request, CancellationToken ct)
    {
        var options = _options.CurrentValue;
        if (!options.Enabled) return AiResult<AiChatResponse>.Refuse(AiRefusal.Disabled);

        var isGuest = request.UserAccountId is null;
        if (isGuest && !options.GuestsEnabled) return AiResult<AiChatResponse>.Refuse(AiRefusal.GuestsDisabled);

        var text = (request.Text ?? string.Empty).Trim();
        if (text.Length > Math.Max(1, options.MaxMessageCharacters)) return AiResult<AiChatResponse>.Refuse(AiRefusal.Invalid);

        var language = SupportedPreferences.NormalizeLanguage(request.UiLanguage) ?? SupportedPreferences.FallbackLanguage;

        AiConversation? conversation = null;
        if (!isGuest && request.ConversationId is { } conversationId)
        {
            conversation = await _conversations.GetOwnedAsync(conversationId, request.UserAccountId!.Value, ct);
            if (conversation is null) return AiResult<AiChatResponse>.Refuse(AiRefusal.NotFound);

            // A retried request (same client id) gets the answer it already has, without counting it again.
            if (request.ClientMessageId is { } clientId && FindAnswerTo(conversation, clientId) is { } earlier)
                return AiResult<AiChatResponse>.Ok(await RebuildAsync(conversation, earlier, language, ct));
        }

        var subject = isGuest ? _quota.GuestKey(request.GuestFingerprint) : AiQuota.UserKey(request.UserAccountId!.Value);
        var (refusal, usage) = await _quota.TryConsumeAsync(subject, isGuest, ct);
        if (refusal != AiRefusal.None) return AiResult<AiChatResponse>.Refuse(refusal, usage);

        var previous = isGuest
            ? (request.PreviousFilter is null ? null : AiSearchPlanner.Sanitize(request.PreviousFilter))
            : LastFilter(conversation);

        var (response, payload) = request.CompareIds is { Count: > 0 } ids
            ? await CompareAsync(ids, language, ct)
            : await AnswerAsync(text, previous, language, options, ct);

        ApplicationTelemetry.RecordProductEvent(ApplicationTelemetry.ProductEvents.ListingSearch, "ai-" + response.Kind);

        if (isGuest)
            return AiResult<AiChatResponse>.Ok(response with { Usage = usage }, usage);

        var now = _clock.GetUtcNow().UtcDateTime;
        var retention = TimeSpan.FromDays(Math.Clamp(options.ConversationRetentionDays, 1, 365));
        if (conversation is null)
        {
            conversation = AiConversation.Start(request.UserAccountId!.Value, language, now, retention);
            _conversations.Add(conversation);
        }

        var userText = text.Length == 0 ? "⇄" : text;
        var (_, assistant) = conversation.AddExchange(
            userText, request.ClientMessageId, response.Text,
            JsonSerializer.Serialize(payload, PayloadJson), AiMessageStatus.Ok, now, retention);
        await _conversations.SaveChangesAsync(ct);

        return AiResult<AiChatResponse>.Ok(response with
        {
            ConversationId = conversation.Id,
            MessageId = assistant.Id,
            Usage = usage
        }, usage);
    }

    private async Task<(AiChatResponse, AiMessagePayload)> AnswerAsync(
        string text, AiUnderstoodFilter? previous, string uiLanguage, HudhudAiOptions options, CancellationToken ct)
    {
        var intent = (await _intents.ResolveAsync(text, ct)).Intent;
        var language = intent.RequestedLanguage ?? uiLanguage;

        switch (intent.Kind)
        {
            case AiIntentKind.Valuation:
                return (Simple("out-of-scope", language, AiReplyTexts.Valuation(language)), new AiMessagePayload("out-of-scope", null, [], null));
            case AiIntentKind.Help:
                return (Simple("help", language, AiReplyTexts.Help(language)) with { Suggestions = AiReplyTexts.HelpSuggestions(language) },
                    new AiMessagePayload("help", null, [], null));
            case AiIntentKind.Unclear when previous is null:
                return (Simple("clarify", language, AiReplyTexts.Clarify(language)) with { Suggestions = AiReplyTexts.HelpSuggestions(language) },
                    new AiMessagePayload("clarify", null, [], null));
        }

        var filter = await _planner.PlanAsync(intent, previous, language, ct);
        if (filter.IsEmpty)
        {
            return (Simple("clarify", language, AiReplyTexts.Clarify(language)) with { Suggestions = AiReplyTexts.HelpSuggestions(language) },
                new AiMessagePayload("clarify", null, [], null));
        }

        var pageSize = Math.Clamp(options.ResultCards, 1, 10);
        var page = await _sender.Send(new GetPropertiesListQuery(AiSearchPlanner.ToFilter(filter, pageSize)), ct);
        var cards = page.Items.Select(p => AiCards.ToCard(p, filter.ListingType)).ToList();

        var notes = new List<string>();
        if (filter.CurrencyGuessed && filter.CurrencyCode is { } currency) notes.Add(AiReplyTexts.CurrencyGuess(language, currency));
        if (filter.PlaceText is { } placeText) notes.Add(AiReplyTexts.PlaceAsText(language, placeText));

        var kind = cards.Count == 0 ? "no-results" : "results";
        var head = cards.Count == 0 ? AiReplyTexts.NoResults(language) : AiReplyTexts.Results(language, page.TotalCount, cards.Count);
        var response = new AiChatResponse
        {
            Kind = kind,
            Language = language,
            Text = notes.Count == 0 ? head : head + "\n" + string.Join("\n", notes),
            UnderstoodFilter = filter,
            Results = new AiSearchResults(page.TotalCount, AiSearchPlanner.ToSearchUrl(filter), AiSearchPlanner.SearchUrlCovers(filter), cards),
            Suggestions = cards.Count == 0 ? [] : AiReplyTexts.ResultSuggestions(language)
        };
        return (response, new AiMessagePayload(kind, filter, cards.Select(c => c.Id).ToList(), page.TotalCount));
    }

    private async Task<(AiChatResponse, AiMessagePayload)> CompareAsync(IReadOnlyList<Guid> ids, string language, CancellationToken ct)
    {
        var listings = new List<PropertyDto>();
        foreach (var id in ids.Distinct().Take(4))
        {
            if (await _sender.Send(new GetPropertyByIdQuery(id), ct) is { } listing)
                listings.Add(listing);
        }

        if (listings.Count < 2)
            return (Simple("clarify", language, AiReplyTexts.ComparisonUnavailable(language)), new AiMessagePayload("clarify", null, [], null));

        var comparison = AiCards.Compare(listings);
        var response = new AiChatResponse
        {
            Kind = "comparison",
            Language = language,
            Text = AiReplyTexts.Comparison(language),
            Comparison = comparison
        };
        return (response, new AiMessagePayload("comparison", null, listings.Select(l => l.Id).ToList(), null));
    }

    private static AiChatResponse Simple(string kind, string language, string text) => new() { Kind = kind, Language = language, Text = text };

    private static AiMessage? FindAnswerTo(AiConversation conversation, Guid clientMessageId)
    {
        var ordered = conversation.Messages.OrderBy(m => m.CreatedAt).ThenBy(m => m.Role).ToList();
        var index = ordered.FindIndex(m => m.Role == AiMessageRole.User && m.ClientMessageId == clientMessageId);
        return index >= 0 && index + 1 < ordered.Count && ordered[index + 1].Role == AiMessageRole.Assistant ? ordered[index + 1] : null;
    }

    private static AiUnderstoodFilter? LastFilter(AiConversation? conversation)
    {
        if (conversation is null) return null;
        foreach (var message in conversation.Messages.Where(m => m.Role == AiMessageRole.Assistant).OrderByDescending(m => m.CreatedAt))
        {
            var payload = ReadPayload(message.PayloadJson);
            if (payload?.Filter is { } filter) return AiSearchPlanner.Sanitize(filter);
        }
        return null;
    }

    internal static AiMessagePayload? ReadPayload(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<AiMessagePayload>(json, PayloadJson); }
        catch (JsonException) { return null; }
    }

    private async Task<AiChatResponse> RebuildAsync(AiConversation conversation, AiMessage answer, string language, CancellationToken ct)
    {
        var payload = ReadPayload(answer.PayloadJson);
        IReadOnlyList<AiPropertyCard> cards = [];
        if (payload is { Ids.Count: > 0 })
        {
            var page = await _sender.Send(new GetAiListingCardsQuery(payload.Ids, payload.Filter?.ListingType), ct);
            cards = page;
        }

        return new AiChatResponse
        {
            ConversationId = conversation.Id,
            MessageId = answer.Id,
            Kind = payload?.Kind ?? "results",
            Language = language,
            Text = answer.Content,
            UnderstoodFilter = payload?.Filter,
            Results = payload?.Filter is null ? null : new AiSearchResults(payload.Total ?? cards.Count, AiSearchPlanner.ToSearchUrl(payload.Filter), AiSearchPlanner.SearchUrlCovers(payload.Filter), cards)
        };
    }
}

/// <summary>Cards for listing ids in the given order; listings that are no longer public are left out.</summary>
public sealed record GetAiListingCardsQuery(IReadOnlyList<Guid> Ids, string? PreferredListingType) : IRequest<IReadOnlyList<AiPropertyCard>>;

public sealed class GetAiListingCardsQueryHandler : IRequestHandler<GetAiListingCardsQuery, IReadOnlyList<AiPropertyCard>>
{
    private readonly IAiListingReader _reader;

    public GetAiListingCardsQueryHandler(IAiListingReader reader) => _reader = reader;

    public async Task<IReadOnlyList<AiPropertyCard>> Handle(GetAiListingCardsQuery request, CancellationToken ct)
    {
        var ids = request.Ids.Distinct().Take(100).ToList();
        if (ids.Count == 0) return [];
        var listings = (await _reader.GetPublicAsync(ids, ct)).ToDictionary(l => l.Id);
        return ids.Where(listings.ContainsKey).Select(id => AiCards.ToCard(listings[id], request.PreferredListingType)).ToList();
    }
}
