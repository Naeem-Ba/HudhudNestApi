using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Marketing.Entities;

namespace HudhudNestApi.Application.Marketing.HomeCards;

/// <summary>The home page carousel for one visitor. Public: a token only adds the caller's own saved searches.</summary>
public sealed record GetHomeCardsQuery(HomeCardsRequest Request) : IRequest<HomeCardsResponse>;

public sealed class GetHomeCardsQueryHandler : IRequestHandler<GetHomeCardsQuery, HomeCardsResponse>
{
    private readonly HomeInterestResolver _resolver;
    private readonly IHomeCardCandidateReader _reader;
    private readonly IHomeCardRepository _cards;
    private readonly IHomeCardsCache _cache;
    private readonly ICurrentUserService _currentUser;
    private readonly HomeCardsOptions _options;
    private readonly ILogger<GetHomeCardsQueryHandler> _logger;

    public GetHomeCardsQueryHandler(
        HomeInterestResolver resolver,
        IHomeCardCandidateReader reader,
        IHomeCardRepository cards,
        IHomeCardsCache cache,
        ICurrentUserService currentUser,
        IOptions<HomeCardsOptions> options,
        ILogger<GetHomeCardsQueryHandler> logger)
    {
        _resolver = resolver;
        _reader = reader;
        _cards = cards;
        _cache = cache;
        _currentUser = currentUser;
        _options = options.Value;
        _logger = logger;
    }

    public async Task<HomeCardsResponse> Handle(GetHomeCardsQuery query, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var rotation = Math.Clamp(_options.RotationSeconds, 4, 30);
        if (!_options.Enabled)
            return new HomeCardsResponse([], rotation, nameof(HomeInterestSource.None), now);

        var request = query.Request;
        var language = NormalizeLanguage(request.Language);
        var signedIn = _currentUser.IsAuthenticated && _currentUser.UserId is not null;
        var viewer = HomeViewer.From(signedIn, _currentUser.Roles);

        HomeInterest interest;
        try
        {
            interest = await _resolver.ResolveAsync(request, signedIn ? _currentUser.UserId : null, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A failed interest lookup must not take the home page down: show the general carousel instead.
            _logger.LogWarning(ex, "Home cards: the visitor's interest could not be resolved; using the general carousel.");
            interest = HomeInterest.Unknown;
        }

        var intent = IntentOf(request, interest);

        // The answer depends only on the resolved interest, the language and the audience class (guest, signed in, office
        // owner, agent), never on who asks, so it is shared between visitors of the same class and holds public listings and
        // campaigns only.
        var key = $"homecards:v2:{language}:{viewer.Code}:{intent}:{interest.Fingerprint()}";
        return await _cache.GetOrCreateAsync(
            key,
            TimeSpan.FromSeconds(Math.Clamp(_options.CacheSeconds, 5, 600)),
            token => BuildAsync(interest, language, viewer, intent, rotation, now, token),
            ct);
    }

    private async Task<HomeCardsResponse> BuildAsync(
        HomeInterest interest, string language, HomeViewer viewer, string? intent, int rotation, DateTime now, CancellationToken ct)
    {
        var properties = new List<HomeSlideDto>();
        int? governorateForCampaigns = interest.Area.GovernorateId;

        try
        {
            // Short-stay is a separate catalogue: for that intent only campaigns are shown, never property cards.
            if (intent != "shortStay")
            {
                var centre = await ResolveCentreAsync(interest, ct);
                var candidates = await _reader.ReadAsync(interest, centre, Math.Clamp(_options.CandidateLimit, 20, 400), ct);
                var rates = interest.Criteria.HasPrice && !string.IsNullOrWhiteSpace(interest.Criteria.CurrencyCode)
                    ? await _reader.LoadRatesAsync(ct)
                    : Listings.Currencies.CurrencyRates.Empty;

                governorateForCampaigns ??= await ResolveGovernorateAsync(interest, candidates, ct);

                var chosen = HomeCardMatching.Select(candidates, interest, _options, rates, now);
                properties.AddRange(chosen.Select(s => ToSlide(s, interest)));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The matching service failing must never blank the page: campaigns below are still served.
            _logger.LogWarning(ex, "Home cards: matching failed; serving campaigns only.");
            properties.Clear();
        }

        var promos = await BuildPromosAsync(language, viewer, intent, governorateForCampaigns, now, ct);
        var slides = Compose(properties, promos);
        return new HomeCardsResponse(slides, rotation, interest.Source.ToString(), now);
    }

    private async Task<(double Latitude, double Longitude)?> ResolveCentreAsync(HomeInterest interest, CancellationToken ct)
        => interest.Area.IsKnown ? await _reader.ResolveCenterAsync(interest.Area, ct) : null;

    private async Task<int?> ResolveGovernorateAsync(HomeInterest interest, IReadOnlyList<HomeCandidate> candidates, CancellationToken ct)
    {
        if (interest.Area.DistrictId is not null || interest.Area.NeighborhoodId is not null)
            return await _reader.ResolveGovernorateAsync(interest.Area, ct);

        // A device position knows no governorate: the nearest listing within the last circle tells which one it is in.
        if (interest.Area.HasPoint)
        {
            var lastRingMeters = (_options.RingsKm.Length > 0 ? _options.RingsKm.Max() : 20d) * 1000d;
            return candidates.Where(c => c.DistanceMeters is { } d && d <= lastRingMeters && c.GovernorateId is not null)
                .OrderBy(c => c.DistanceMeters).Select(c => c.GovernorateId).FirstOrDefault();
        }

        return null;
    }

    private HomeSlideDto ToSlide(ScoredCandidate s, HomeInterest interest)
    {
        var c = s.Candidate;
        var rent = c.ListingType == nameof(ListingType.ForRent) ||
                   (c.ListingType == nameof(ListingType.ForRentAndSale) && interest.Criteria.ListingType == ListingType.ForRent);
        var price = rent ? c.ColdRent ?? c.WarmRent : c.PurchasePrice ?? c.ColdRent ?? c.WarmRent;
        var monthly = price is not null && (rent || c.PurchasePrice is null);

        var reason = s.CountsAsFeatured
            ? (interest.Area.IsKnown ? "featured_in_area" : "featured")
            : interest.Source switch
            {
                HomeInterestSource.CurrentSearch => "match_search",
                HomeInterestSource.SavedSearch => "match_saved_search",
                HomeInterestSource.LastSearchArea => "match_last_area",
                HomeInterestSource.DeviceLocation => "near_you",
                HomeInterestSource.DefaultArea => "match_area",
                _ => "latest"
            };

        return new HomeSlideDto(
            "property", c.Id.ToString(), reason,
            new HomePropertySlideDto(
                c.Id, c.Title, c.ListingType, c.PropertyTypeId, c.GovernorateId, c.DistrictId, c.NeighborhoodId,
                c.MainImageUrl, price, c.CurrencyCode, monthly, c.Area, c.Rooms, s.CountsAsFeatured,
                HomeCardMatching.TierName(s.Tier)),
            null);
    }

    private async Task<List<(HomeSlideDto Slide, bool Pinned)>> BuildPromosAsync(
        string language, HomeViewer viewer, string? intent, int? governorateId, DateTime now, CancellationToken ct)
    {
        var live = await _cards.GetLiveAsync(now, ct);
        return live
            .Where(card => PromoRules.IsEligible(card, language, viewer, intent, governorateId, now))
            .OrderByDescending(card => card.Priority)
            .ThenByDescending(card => card.StartsAtUtc ?? card.PublishedAt ?? card.CreatedAt)
            .Take(Math.Max(0, _options.MaxPromoCards))
            .Select(card => (PromoRules.ToSlide(card, language), card.Priority >= _options.PinnedPriority))
            .ToList();
    }

    /// <summary>Pinned campaigns first, then listings with a campaign after every few, then the rest of the campaigns. Each card once.</summary>
    private IReadOnlyList<HomeSlideDto> Compose(List<HomeSlideDto> properties, List<(HomeSlideDto Slide, bool Pinned)> promos)
    {
        var result = promos.Where(p => p.Pinned).Select(p => p.Slide).ToList();
        var rest = new Queue<HomeSlideDto>(promos.Where(p => !p.Pinned).Select(p => p.Slide));
        var every = Math.Max(1, _options.PromoEvery);

        for (var i = 0; i < properties.Count; i++)
        {
            result.Add(properties[i]);
            if ((i + 1) % every == 0 && rest.Count > 0)
                result.Add(rest.Dequeue());
        }

        result.AddRange(rest);
        return result.DistinctBy(s => s.Id).ToList();
    }

    public static string NormalizeLanguage(string? language)
    {
        var l = (language ?? string.Empty).Trim().ToLowerInvariant();
        if (l.Length >= 2)
            l = l[..2];
        return HomeCard.Languages.Contains(l) ? l : "ar";
    }

    public static string? IntentOf(HomeCardsRequest request, HomeInterest interest)
    {
        var explicitIntent = request.Intent?.Trim().ToLowerInvariant();
        if (explicitIntent is "sale" or "rent" or "shortstay")
            return explicitIntent == "shortstay" ? "shortStay" : explicitIntent;

        return interest.Criteria.ListingType switch
        {
            ListingType.ForSale => "sale",
            ListingType.ForRent => "rent",
            _ => null
        };
    }
}

/// <summary>
/// The audience class of whoever is asking: only what a campaign audience needs, derived from the role claims of a signed-in
/// caller. An office is an office owner (role AgencyOwner); an agent is an independent agent (Agent) or an agent working under
/// an office (AgencyAgent). Nothing about the person is kept; <see cref="Code"/> is part of the shared cache key.
/// </summary>
public readonly record struct HomeViewer(bool SignedIn, bool IsOffice, bool IsAgent)
{
    public static HomeViewer From(bool signedIn, IEnumerable<string>? roles)
    {
        if (!signedIn)
            return new HomeViewer(false, false, false);

        var set = new HashSet<string>(roles ?? [], StringComparer.OrdinalIgnoreCase);
        return new HomeViewer(
            true,
            set.Contains(HudhudNestApi.Domain.Users.Constants.RoleNames.AgencyOwner),
            set.Contains(HudhudNestApi.Domain.Users.Constants.RoleNames.Agent) || set.Contains(HudhudNestApi.Domain.Users.Constants.RoleNames.AgencyAgent));
    }

    /// <summary>0 guest, 1 signed in, plus 2 for an office owner and 4 for an agent.</summary>
    public int Code => !SignedIn ? 0 : 1 + (IsOffice ? 2 : 0) + (IsAgent ? 4 : 0);
}

/// <summary>Who may see a campaign card, and how it is turned into the card shape the page renders.</summary>
public static class PromoRules
{
    public static bool IsEligible(HomeCard card, string language, HomeViewer viewer, string? intent, int? governorateId, DateTime now)
    {
        if (!card.IsLive(now))
            return false;

        // The visitor's language must be one the card was written in, and that text must be complete: a card is never
        // shown in a language it was not written for, and nothing is machine-translated on the way out.
        var text = card.Translations.FirstOrDefault(t => t.Language == language);
        if (text is null || string.IsNullOrWhiteSpace(text.Title) || string.IsNullOrWhiteSpace(text.Description))
            return false;
        if (card.ShowCta && (string.IsNullOrWhiteSpace(text.CtaLabel) || string.IsNullOrWhiteSpace(card.LinkUrl)))
            return false;

        var accountOk = card.AccountAudience switch
        {
            HomeCardAccountAudience.SignedIn => viewer.SignedIn,
            HomeCardAccountAudience.Guests => !viewer.SignedIn,
            HomeCardAccountAudience.Offices => viewer.IsOffice,
            HomeCardAccountAudience.Agents => viewer.IsAgent,
            _ => true
        };
        if (!accountOk)
            return false;

        if (card.Intents != HomeCardIntents.None)
        {
            var flag = intent switch
            {
                "sale" => HomeCardIntents.Sale,
                "rent" => HomeCardIntents.Rent,
                "shortStay" => HomeCardIntents.ShortStay,
                _ => HomeCardIntents.None
            };
            // An intent-targeted card needs the visitor's own search to say that intent: it is never guessed.
            if (flag == HomeCardIntents.None || !card.Intents.HasFlag(flag))
                return false;
        }

        if (card.TargetGovernorateIds.Count > 0 && (governorateId is null || !card.TargetGovernorateIds.Contains(governorateId.Value)))
            return false;

        return true;
    }

    public static HomeSlideDto ToSlide(HomeCard card, string language)
    {
        var text = card.Translations.First(t => t.Language == language);
        return new HomeSlideDto(
            "promo", card.Id.ToString(), "campaign",
            null,
            new HomePromoSlideDto(
                card.Id, card.Badge.ToString(), card.ImageUrl, text.Title, text.Description,
                card.ShowCta ? text.CtaLabel : null, card.LinkUrl,
                card.LinkUrl is not null && HomeCardLink.IsExternal(card.LinkUrl), language));
    }
}
