using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using HudhudNestApi.Application.Agencies.Analytics;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Currencies;
using HudhudNestApi.Application.Listings.Views;
using HudhudNestApi.Application.Marketing.HomeCards;
using HudhudNestApi.Application.Search.Interfaces;
using HudhudNestApi.Domain.Enums;
using HudhudNestApi.Domain.Marketing.Entities;
using HudhudNestApi.Domain.Search.Entities;

namespace HudhudNestApi.Application.Tests.Marketing.HomeCards;

internal sealed class FakeReader : IHomeCardCandidateReader
{
    public List<HomeCandidate> Candidates { get; } = [];
    public (double, double)? Centre { get; set; }
    public int? Governorate { get; set; }
    public int? Home { get; set; }
    public bool Throw { get; set; }
    public int ReadCalls { get; private set; }
    public HomeInterest? LastInterest { get; private set; }

    public Task<(double Latitude, double Longitude)?> ResolveCenterAsync(HomeArea area, CancellationToken ct = default)
        => Task.FromResult(area.HasPoint ? (area.Latitude!.Value, area.Longitude!.Value) : Centre);

    public Task<int?> ResolveGovernorateAsync(HomeArea area, CancellationToken ct = default) => Task.FromResult(Governorate);

    public Task<IReadOnlyList<HomeCandidate>> ReadAsync(HomeInterest interest, (double Latitude, double Longitude)? center, int limit, CancellationToken ct = default)
    {
        ReadCalls++;
        LastInterest = interest;
        if (Throw) throw new InvalidOperationException("db down");
        return Task.FromResult<IReadOnlyList<HomeCandidate>>(Candidates.ToList());
    }

    public Task<CurrencyRates> LoadRatesAsync(CancellationToken ct = default) => Task.FromResult(CurrencyRates.Empty);
    public Task<int?> GetHomeGovernorateAsync(Guid userId, CancellationToken ct = default) => Task.FromResult(Home);
}

internal sealed class DictCache : IHomeCardsCache
{
    public Dictionary<string, object> Store { get; } = [];

    public async Task<T> GetOrCreateAsync<T>(string key, TimeSpan ttl, Func<CancellationToken, Task<T>> factory, CancellationToken ct = default)
    {
        if (Store.TryGetValue(key, out var hit)) return (T)hit;
        var value = await factory(ct);
        Store[key] = value!;
        return value;
    }
}

public sealed class HomeInterestResolverTests
{
    private static readonly Guid User = Guid.NewGuid();

    private static (HomeInterestResolver Resolver, FakeReader Reader, Mock<ISavedSearchRepository> Saved) Build(HomeCardsOptions? options = null)
    {
        var saved = new Mock<ISavedSearchRepository>();
        saved.Setup(x => x.GetByUserIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var reader = new FakeReader();
        return (new HomeInterestResolver(saved.Object, reader, Options.Create(options ?? new HomeCardsOptions())), reader, saved);
    }

    private static SavedSearch Saved(int? gov = 5, ListingType? type = ListingType.ForRent, bool paused = false)
    {
        var s = SavedSearch.Create(User, null, null, null, null, gov, null, null, null, type, null, null, null, null, null, null, null);
        if (paused) s.Pause(DateTime.UtcNow);
        return s;
    }

    [Fact]
    public async Task Current_search_wins_over_everything_and_the_saved_search_is_not_even_read()
    {
        var (resolver, _, saved) = Build();
        var interest = await resolver.ResolveAsync(new HomeCardsRequest { GovernorateId = 2, ListingType = (int)ListingType.ForSale, LastGovernorateId = 9 }, User, default);

        Assert.Equal(HomeInterestSource.CurrentSearch, interest.Source);
        Assert.Equal(2, interest.Area.GovernorateId);
        Assert.Equal(ListingType.ForSale, interest.Criteria.ListingType);
        saved.Verify(x => x.GetByUserIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Saved_search_is_used_for_a_signed_in_visitor_with_no_current_search_and_never_blended()
    {
        var (resolver, _, saved) = Build();
        saved.Setup(x => x.GetByUserIdAsync(User, It.IsAny<CancellationToken>())).ReturnsAsync([Saved(gov: 5, type: ListingType.ForRent)]);

        var interest = await resolver.ResolveAsync(new HomeCardsRequest { LastGovernorateId = 9 }, User, default);

        Assert.Equal(HomeInterestSource.SavedSearch, interest.Source);
        Assert.Equal(5, interest.Area.GovernorateId); // not the last-area 9: sources are not mixed
        Assert.Equal(ListingType.ForRent, interest.Criteria.ListingType);
    }

    [Fact]
    public async Task A_paused_saved_search_is_ignored()
    {
        var (resolver, _, saved) = Build();
        saved.Setup(x => x.GetByUserIdAsync(User, It.IsAny<CancellationToken>())).ReturnsAsync([Saved(paused: true)]);

        var interest = await resolver.ResolveAsync(new HomeCardsRequest { LastGovernorateId = 9 }, User, default);

        Assert.Equal(HomeInterestSource.LastSearchArea, interest.Source);
    }

    [Fact]
    public async Task A_guest_never_reads_any_saved_search()
    {
        var (resolver, _, saved) = Build();
        var interest = await resolver.ResolveAsync(new HomeCardsRequest { LastGovernorateId = 9 }, null, default);

        Assert.Equal(HomeInterestSource.LastSearchArea, interest.Source);
        saved.Verify(x => x.GetByUserIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Priority_continues_last_area_then_device_then_account_home_then_default()
    {
        var (resolver, reader, _) = Build(new HomeCardsOptions { DefaultGovernorateId = 7 });

        var last = await resolver.ResolveAsync(new HomeCardsRequest { LastGovernorateId = 3, Latitude = 33.5, Longitude = 36.3 }, null, default);
        Assert.Equal(HomeInterestSource.LastSearchArea, last.Source);

        var device = await resolver.ResolveAsync(new HomeCardsRequest { Latitude = 33.5123, Longitude = 36.3099 }, null, default);
        Assert.Equal(HomeInterestSource.DeviceLocation, device.Source);

        reader.Home = 4;
        var home = await resolver.ResolveAsync(new HomeCardsRequest(), User, default);
        Assert.Equal(HomeInterestSource.DefaultArea, home.Source);
        Assert.Equal(4, home.Area.GovernorateId);

        var def = await resolver.ResolveAsync(new HomeCardsRequest(), null, default);
        Assert.Equal(7, def.Area.GovernorateId);
    }

    [Fact]
    public async Task Nothing_known_gives_the_unknown_interest()
    {
        var (resolver, _, _) = Build();
        var interest = await resolver.ResolveAsync(new HomeCardsRequest(), null, default);
        Assert.Equal(HomeInterestSource.None, interest.Source);
        Assert.False(interest.Area.IsKnown);
    }

    [Fact]
    public async Task The_device_point_is_rounded_to_about_a_kilometre_and_invalid_points_are_dropped()
    {
        var (resolver, _, _) = Build();
        var ok = await resolver.ResolveAsync(new HomeCardsRequest { Latitude = 33.51234567, Longitude = 36.30987654 }, null, default);
        Assert.Equal(33.51, ok.Area.Latitude);
        Assert.Equal(36.31, ok.Area.Longitude);

        var bad = await resolver.ResolveAsync(new HomeCardsRequest { Latitude = 123, Longitude = 36 }, null, default);
        Assert.False(bad.Area.HasPoint);
        var nan = await resolver.ResolveAsync(new HomeCardsRequest { Latitude = double.NaN, Longitude = 36 }, null, default);
        Assert.False(nan.Area.HasPoint);
    }

    [Fact]
    public void Garbage_parameters_are_dropped_not_trusted()
    {
        var c = HomeInterestResolver.CriteriaFrom(new HomeCardsRequest
        {
            ListingType = 99,
            PropertyTypeId = -4,
            MinPrice = -5,
            MaxPrice = 5_000_000_000_000_000m,
            CurrencyCode = "DROP TABLE",
            MinRooms = 5000,
            MaxRooms = -1,
            MinArea = 0,
            FloorFrom = 9999
        });
        Assert.True(c.IsEmpty);
    }

    [Fact]
    public void A_reversed_price_range_is_swapped_and_the_currency_is_normalised()
    {
        var c = HomeInterestResolver.CriteriaFrom(new HomeCardsRequest { MinPrice = 500, MaxPrice = 100, CurrencyCode = "usd" });
        Assert.Equal(100m, c.MinPrice);
        Assert.Equal(500m, c.MaxPrice);
        Assert.Equal("USD", c.CurrencyCode);
    }

    [Fact]
    public void The_fingerprint_changes_with_the_answer_and_holds_no_identity()
    {
        var a = new HomeInterest(HomeInterestSource.CurrentSearch, new HomeArea(GovernorateId: 1), new HomeCriteria(ListingType.ForRent));
        var same = new HomeInterest(HomeInterestSource.CurrentSearch, new HomeArea(GovernorateId: 1), new HomeCriteria(ListingType.ForRent));
        var other = a with { Criteria = new HomeCriteria(ListingType.ForSale) };
        Assert.Equal(a.Fingerprint(), same.Fingerprint());
        Assert.NotEqual(a.Fingerprint(), other.Fingerprint());
        Assert.DoesNotContain(User.ToString(), a.Fingerprint());
    }
}

public sealed class GetHomeCardsHandlerTests
{
    private static readonly DateTime Now = DateTime.UtcNow;
    private static readonly Guid Admin = Guid.NewGuid();

    private sealed record Rig(
        GetHomeCardsQueryHandler Handler, FakeReader Reader, DictCache Cache, Mock<IHomeCardRepository> Cards, Mock<ICurrentUserService> User);

    private static Rig Build(HomeCardsOptions? options = null, Guid? signedIn = null, params HomeCard[] live)
    {
        var o = options ?? new HomeCardsOptions();
        var saved = new Mock<ISavedSearchRepository>();
        saved.Setup(x => x.GetByUserIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var reader = new FakeReader();
        var cards = new Mock<IHomeCardRepository>();
        cards.Setup(x => x.GetLiveAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync(live);
        var user = new Mock<ICurrentUserService>();
        user.SetupGet(x => x.IsAuthenticated).Returns(signedIn is not null);
        user.SetupGet(x => x.UserId).Returns(signedIn);
        var cache = new DictCache();
        var resolver = new HomeInterestResolver(saved.Object, reader, Options.Create(o));
        var handler = new GetHomeCardsQueryHandler(resolver, reader, cards.Object, cache, user.Object, Options.Create(o), NullLogger<GetHomeCardsQueryHandler>.Instance);
        return new Rig(handler, reader, cache, cards, user);
    }

    private static HomeCard Published(HomeCardAccountAudience audience = HomeCardAccountAudience.Everyone, int priority = 50, int[]? governorates = null,
        HomeCardIntents intents = HomeCardIntents.None, params (string Lang, string Title)[] texts)
    {
        var card = HomeCard.Create(Admin, Now);
        var list = (texts.Length == 0 ? [("ar", "حملة"), ("en", "Campaign")] : texts)
            .Select(t => HomeCardTranslation.Create(t.Lang, t.Title, "desc", null)).ToList();
        card.UpdateContent(priority, null, null, null, audience, intents, governorates, HomeCardBadge.Offer, null, false, list, Admin, Now);
        card.Publish(Admin, Now);
        return card;
    }

    private static HomeCandidate Listing(bool featured = false, int gov = 1, string type = "ForSale")
        => Cand.Make(listingType: type, gov: gov, featured: featured);

    [Fact]
    public async Task The_answer_mixes_matched_listings_with_a_campaign_every_few_cards()
    {
        var rig = Build(live: Published());
        rig.Reader.Candidates.AddRange(Enumerable.Range(0, 6).Select(_ => Listing()));

        var result = await rig.Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest { GovernorateId = 1, Language = "ar" }), default);

        Assert.Equal(7, result.Slides.Count);
        Assert.Equal("promo", result.Slides[3].Kind); // after the third listing
        Assert.Equal(6, result.Slides.Count(s => s.Kind == "property"));
        Assert.Equal(nameof(HomeInterestSource.CurrentSearch), result.InterestSource);
        Assert.Equal(new HomeCardsOptions().RotationSeconds, result.RotationSeconds);
    }

    [Fact]
    public async Task A_pinned_campaign_comes_first()
    {
        var pinned = Published(priority: 95);
        var rig = Build(live: [Published(priority: 10), pinned]);
        rig.Reader.Candidates.AddRange(Enumerable.Range(0, 3).Select(_ => Listing()));

        var result = await rig.Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest { GovernorateId = 1 }), default);

        Assert.Equal(pinned.Id.ToString(), result.Slides[0].Id);
    }

    [Fact]
    public async Task With_no_listings_only_the_campaigns_remain_and_with_nothing_the_list_is_empty_not_an_error()
    {
        var rig = Build(live: Published());
        var one = await rig.Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest { GovernorateId = 1 }), default);
        Assert.Single(one.Slides);

        var empty = await Build().Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest { GovernorateId = 1 }), default);
        Assert.Empty(empty.Slides);
    }

    [Fact]
    public async Task A_database_failure_in_matching_still_serves_the_campaigns()
    {
        var rig = Build(live: Published());
        rig.Reader.Throw = true;
        var result = await rig.Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest { GovernorateId = 1 }), default);
        Assert.Single(result.Slides);
        Assert.Equal("promo", result.Slides[0].Kind);
    }

    [Fact]
    public async Task A_campaign_is_shown_only_in_a_language_it_was_written_in_with_complete_text()
    {
        var rig = Build(live: Published(texts: [("ar", "حملة")]));
        var en = await rig.Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest { Language = "en" }), default);
        Assert.Empty(en.Slides);

        var ar = await Build(live: Published(texts: [("ar", "حملة")])).Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest { Language = "ar" }), default);
        Assert.Single(ar.Slides);
    }

    [Fact]
    public async Task Audience_by_account_is_enforced_on_the_server()
    {
        var guestsOnly = Published(HomeCardAccountAudience.Guests);
        var membersOnly = Published(HomeCardAccountAudience.SignedIn);

        var asGuest = await Build(live: [guestsOnly, membersOnly]).Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest()), default);
        Assert.Equal([guestsOnly.Id.ToString()], asGuest.Slides.Select(s => s.Id));

        var asMember = await Build(signedIn: Guid.NewGuid(), live: [guestsOnly, membersOnly]).Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest()), default);
        Assert.Equal([membersOnly.Id.ToString()], asMember.Slides.Select(s => s.Id));
    }

    [Fact]
    public async Task A_governorate_campaign_reaches_only_visitors_inside_that_governorate()
    {
        var damascusOnly = Published(governorates: [1]);
        var inside = await Build(live: damascusOnly).Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest { GovernorateId = 1 }), default);
        var outside = await Build(live: damascusOnly).Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest { GovernorateId = 2 }), default);
        var unknown = await Build(live: damascusOnly).Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest()), default);

        Assert.Single(inside.Slides);
        Assert.Empty(outside.Slides);
        Assert.Empty(unknown.Slides);
    }

    [Fact]
    public async Task A_campaign_for_a_district_visitor_is_matched_through_the_districts_governorate()
    {
        var rig = Build(live: Published(governorates: [1]));
        rig.Reader.Governorate = 1;
        var result = await rig.Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest { DistrictId = 77 }), default);
        Assert.Single(result.Slides);
    }

    [Fact]
    public async Task An_intent_targeted_campaign_needs_the_visitors_own_search_to_say_so()
    {
        var rentCard = Published(intents: HomeCardIntents.Rent);
        var none = await Build(live: rentCard).Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest()), default);
        Assert.Empty(none.Slides);

        var rent = await Build(live: rentCard).Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest { ListingType = (int)ListingType.ForRent }), default);
        Assert.Single(rent.Slides);

        var sale = await Build(live: rentCard).Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest { ListingType = (int)ListingType.ForSale }), default);
        Assert.Empty(sale.Slides);
    }

    [Fact]
    public async Task A_short_stay_intent_shows_campaigns_only_never_sale_or_rent_listings()
    {
        var rig = Build(live: Published(intents: HomeCardIntents.ShortStay));
        rig.Reader.Candidates.AddRange(Enumerable.Range(0, 4).Select(_ => Listing()));
        var result = await rig.Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest { Intent = "shortStay", GovernorateId = 1 }), default);

        Assert.Single(result.Slides);
        Assert.Equal("promo", result.Slides[0].Kind);
        Assert.Equal(0, rig.Reader.ReadCalls);
    }

    [Fact]
    public async Task The_answer_is_cached_per_interest_and_language_and_shared_without_identity()
    {
        var rig = Build(live: Published());
        rig.Reader.Candidates.Add(Listing());
        var q = new GetHomeCardsQuery(new HomeCardsRequest { GovernorateId = 1, Language = "ar" });

        await rig.Handler.Handle(q, default);
        await rig.Handler.Handle(q, default);
        Assert.Equal(1, rig.Reader.ReadCalls);

        await rig.Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest { GovernorateId = 2, Language = "ar" }), default);
        await rig.Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest { GovernorateId = 1, Language = "en" }), default);
        Assert.Equal(3, rig.Reader.ReadCalls);
        Assert.All(rig.Cache.Store.Keys, k => Assert.StartsWith("homecards:", k));
    }

    [Fact]
    public async Task One_users_saved_search_never_leaks_into_another_visitors_answer()
    {
        var userA = Guid.NewGuid();
        var saved = new Mock<ISavedSearchRepository>();
        saved.Setup(x => x.GetByUserIdAsync(userA, It.IsAny<CancellationToken>()))
            .ReturnsAsync([SavedSearch.Create(userA, null, null, null, null, 9, null, null, null, ListingType.ForRent, null, null, null, null, null, null, null)]);
        saved.Setup(x => x.GetByUserIdAsync(It.Is<Guid>(g => g != userA), It.IsAny<CancellationToken>())).ReturnsAsync([]);

        var reader = new FakeReader();
        var cache = new DictCache();
        var o = new HomeCardsOptions();
        var cards = new Mock<IHomeCardRepository>();
        cards.Setup(x => x.GetLiveAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);

        GetHomeCardsQueryHandler HandlerFor(Guid? user)
        {
            var u = new Mock<ICurrentUserService>();
            u.SetupGet(x => x.IsAuthenticated).Returns(user is not null);
            u.SetupGet(x => x.UserId).Returns(user);
            return new GetHomeCardsQueryHandler(new HomeInterestResolver(saved.Object, reader, Options.Create(o)), reader, cards.Object, cache, u.Object,
                Options.Create(o), NullLogger<GetHomeCardsQueryHandler>.Instance);
        }

        await HandlerFor(userA).Handle(new GetHomeCardsQuery(new HomeCardsRequest()), default);
        Assert.Equal(9, reader.LastInterest!.Area.GovernorateId);

        // Someone else, same page, no search: must NOT get user A's cached answer built from A's saved search.
        var guest = await HandlerFor(null).Handle(new GetHomeCardsQuery(new HomeCardsRequest()), default);
        Assert.Equal(nameof(HomeInterestSource.None), guest.InterestSource);
        Assert.Equal(2, reader.ReadCalls);
        Assert.Null(reader.LastInterest!.Area.GovernorateId);
    }

    [Fact]
    public async Task Disabled_feature_returns_an_empty_answer_without_touching_the_database()
    {
        var rig = Build(new HomeCardsOptions { Enabled = false }, live: Published());
        var result = await rig.Handler.Handle(new GetHomeCardsQuery(new HomeCardsRequest { GovernorateId = 1 }), default);
        Assert.Empty(result.Slides);
        Assert.Equal(0, rig.Reader.ReadCalls);
        rig.Cards.Verify(x => x.GetLiveAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void Language_is_normalised_to_a_supported_one()
    {
        Assert.Equal("en", GetHomeCardsQueryHandler.NormalizeLanguage("en-US"));
        Assert.Equal("ar", GetHomeCardsQueryHandler.NormalizeLanguage("fr"));
        Assert.Equal("ar", GetHomeCardsQueryHandler.NormalizeLanguage(null));
        Assert.Equal("tr", GetHomeCardsQueryHandler.NormalizeLanguage(" TR "));
    }
}

public sealed class TrackHomeCardEventTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private static (TrackHomeCardEventCommandHandler Handler, Mock<IHomeCardRepository> Repo, HomeCard Card, List<HomeCardEvent> Saved) Build(bool live = true)
    {
        var card = HomeCard.Create(null, Now);
        card.UpdateContent(1, null, null, null, HomeCardAccountAudience.Everyone, HomeCardIntents.None, null, HomeCardBadge.None, null, false,
            [HomeCardTranslation.Create("ar", "a", "b", null)], null, Now);
        if (live) card.Publish(null, Now);

        var saved = new List<HomeCardEvent>();
        var repo = new Mock<IHomeCardRepository>();
        repo.Setup(x => x.GetAsync(card.Id, It.IsAny<CancellationToken>())).ReturnsAsync(card);
        repo.Setup(x => x.TryRecordEventAsync(It.IsAny<HomeCardEvent>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((HomeCardEvent e, CancellationToken _) =>
            {
                var duplicate = saved.Any(s => s.HomeCardId == e.HomeCardId && s.Kind == e.Kind && s.ViewerHash == e.ViewerHash && s.Day == e.Day);
                if (!duplicate) saved.Add(e);
                return !duplicate;
            });
        var policy = new Mock<IListingViewPolicy>();
        policy.Setup(x => x.HashViewer(It.IsAny<string>())).Returns<string>(s => "h:" + s);
        return (new TrackHomeCardEventCommandHandler(repo.Object, policy.Object), repo, card, saved);
    }

    private static AudienceContext Visitor(string token = "abcdefabcdefabcdef12", Guid? user = null, bool admin = false, bool bot = false, bool test = false)
        => new(user, admin, token, "fp", bot, test);

    [Fact]
    public async Task A_viewer_counts_once_per_card_per_kind_per_day_but_impression_and_click_are_separate()
    {
        var (h, _, card, saved) = Build();
        var imp = new TrackHomeCardEventCommand(card.Id, HomeCardEventKind.Impression, "ar", "mobile", 1, Visitor());

        Assert.True((await h.Handle(imp, default)).Counted);
        var again = await h.Handle(imp, default);
        Assert.False(again.Counted);
        Assert.Equal("already-counted", again.Reason);
        Assert.True((await h.Handle(imp with { Kind = HomeCardEventKind.Click }, default)).Counted);
        Assert.True((await h.Handle(imp with { Audience = Visitor("zzzzzzzzzzzzzzzzzzzz") }, default)).Counted);
        Assert.Equal(3, saved.Count);
    }

    [Theory]
    [InlineData(true, false, false, "automated")]
    [InlineData(false, true, false, "test-traffic")]
    [InlineData(false, false, true, "admin")]
    public async Task Bots_test_traffic_and_admins_are_not_counted(bool bot, bool test, bool admin, string reason)
    {
        var (h, repo, card, _) = Build();
        var r = await h.Handle(new TrackHomeCardEventCommand(card.Id, HomeCardEventKind.Click, "ar", "desktop", null, Visitor(bot: bot, test: test, admin: admin)), default);
        Assert.False(r.Counted);
        Assert.Equal(reason, r.Reason);
        repo.Verify(x => x.TryRecordEventAsync(It.IsAny<HomeCardEvent>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_card_that_is_not_live_or_does_not_exist_is_a_404_and_is_never_counted()
    {
        var (h, repo, card, _) = Build(live: false);
        await Assert.ThrowsAsync<NotFoundException>(() => h.Handle(new TrackHomeCardEventCommand(card.Id, HomeCardEventKind.Impression, "ar", null, null, Visitor()), default));
        await Assert.ThrowsAsync<NotFoundException>(() => h.Handle(new TrackHomeCardEventCommand(Guid.NewGuid(), HomeCardEventKind.Impression, "ar", null, null, Visitor()), default));
        repo.Verify(x => x.TryRecordEventAsync(It.IsAny<HomeCardEvent>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Untrusted_context_is_normalised_before_it_is_stored_and_the_viewer_is_stored_only_as_a_hash()
    {
        var (h, _, card, saved) = Build();
        await h.Handle(new TrackHomeCardEventCommand(card.Id, HomeCardEventKind.Impression, "xx-evil", "<script>", 99999, Visitor()), default);

        var e = Assert.Single(saved);
        Assert.Equal("ar", e.Language);
        Assert.Equal("desktop", e.Device);
        Assert.Null(e.GovernorateId);
        Assert.StartsWith("h:homecard:", e.ViewerHash);
    }
}

public sealed class SaveHomeCardValidatorTests
{
    private static SaveHomeCardCommandValidator Validator() => new(Options.Create(new HomeCardsOptions()));

    private static HomeCardUpsertRequest Body(string? link = null, string audience = "Everyone", string badge = "None", DateTime? start = null, DateTime? end = null,
        string? lang = "ar", string title = "t", IReadOnlyList<int>? govs = null, IReadOnlyList<string>? intents = null, int priority = 10, string? zone = null)
        => new(priority, start, end, zone, audience, intents, govs, badge, link, false, [new HomeCardTranslationDto(lang!, title, "d", null)]);

    private static bool Valid(HomeCardUpsertRequest b) => Validator().Validate(new SaveHomeCardCommand(null, b, Guid.NewGuid(), null)).IsValid;

    [Fact] public void A_normal_card_is_valid() => Assert.True(Valid(Body(link: "/search")));
    [Fact] public void An_external_foreign_link_is_refused() => Assert.False(Valid(Body(link: "https://evil.example/x")));
    [Fact] public void A_javascript_link_is_refused() => Assert.False(Valid(Body(link: "javascript:alert(1)")));
    [Fact]
    public void Unknown_audience_badge_intent_and_language_are_refused()
    {
        Assert.False(Valid(Body(audience: "Admins")));
        Assert.False(Valid(Body(badge: "Gold")));
        Assert.False(Valid(Body(intents: ["Buy"])));
        Assert.False(Valid(Body(lang: "fr")));
    }
    [Fact] public void Reversed_schedule_is_refused() => Assert.False(Valid(Body(start: DateTime.UtcNow.AddDays(2), end: DateTime.UtcNow.AddDays(1))));
    [Fact] public void Priority_outside_zero_to_hundred_is_refused() { Assert.False(Valid(Body(priority: 101))); Assert.False(Valid(Body(priority: -1))); }
    [Fact] public void Too_long_text_is_refused() => Assert.False(Valid(Body(title: new string('x', 81))));
    [Fact] public void A_bad_time_zone_is_refused() => Assert.False(Valid(Body(zone: "Mars/<x>")));
    [Fact] public void Too_many_governorates_are_refused() => Assert.False(Valid(Body(govs: Enumerable.Range(1, 21).ToArray())));
}
