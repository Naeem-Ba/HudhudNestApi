using MediatR;
using HudhudNestApi.Application.Agencies.Analytics;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Listings.Views;
using HudhudNestApi.Domain.Marketing.Entities;

namespace HudhudNestApi.Application.Marketing.HomeCards;

/// <summary>
/// "This campaign card was shown / clicked." Everything the client could lie about is decided here: whether the card is
/// live (a hidden card is a 404 and is never counted), who the viewer is (a keyed hash, one row per viewer per card per
/// kind per day), and whether the traffic counts at all (bots, test traffic and administrators do not).
/// </summary>
public sealed record TrackHomeCardEventCommand(
    Guid CardId,
    HomeCardEventKind Kind,
    string? Language,
    string? Device,
    int? GovernorateId,
    AudienceContext Audience) : IRequest<TrackHomeCardEventResult>;

public sealed class TrackHomeCardEventCommandHandler : IRequestHandler<TrackHomeCardEventCommand, TrackHomeCardEventResult>
{
    private static readonly string[] Devices = ["mobile", "tablet", "desktop"];

    private readonly IHomeCardRepository _cards;
    private readonly IListingViewPolicy _policy;

    public TrackHomeCardEventCommandHandler(IHomeCardRepository cards, IListingViewPolicy policy)
    { _cards = cards; _policy = policy; }

    public async Task<TrackHomeCardEventResult> Handle(TrackHomeCardEventCommand request, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var card = await _cards.GetAsync(request.CardId, ct);
        if (card is null || !card.IsLive(now))
            throw new NotFoundException("Card was not found.");

        var audience = request.Audience;
        if (audience.IsTestTraffic) return new TrackHomeCardEventResult(false, "test-traffic");
        if (audience.IsAutomated) return new TrackHomeCardEventResult(false, "automated");
        if (audience.IsAdmin) return new TrackHomeCardEventResult(false, "admin");

        var identity = audience.UserId is { } user ? $"u:{user:N}"
            : ListingViewIdentity.IsValidVisitorToken(audience.VisitorToken) ? $"v:{audience.VisitorToken}"
            : $"f:{audience.Fingerprint ?? "unknown"}";

        var counted = await _cards.TryRecordEventAsync(new HomeCardEvent
        {
            HomeCardId = card.Id,
            Kind = request.Kind,
            // The same keyed hash the listing counters use, with a prefix of its own: the two never share a value.
            ViewerHash = _policy.HashViewer($"homecard:{identity}"),
            Day = DateOnly.FromDateTime(now),
            OccurredAt = now,
            Language = GetHomeCardsQueryHandler.NormalizeLanguage(request.Language),
            Device = Devices.Contains(request.Device ?? string.Empty) ? request.Device! : "desktop",
            GovernorateId = request.GovernorateId is > 0 and < 1000 ? request.GovernorateId : null
        }, ct);

        return new TrackHomeCardEventResult(counted, counted ? null : "already-counted");
    }
}

/// <summary>Visitor ids are random ids our clients generate: 16-64 characters of [A-Za-z0-9-] (the same rule as the listing view counter).</summary>
internal static class ListingViewIdentity
{
    public static bool IsValidVisitorToken(string? token) => RecordListingViewCommandHandler.IsValidVisitorToken(token);
}
