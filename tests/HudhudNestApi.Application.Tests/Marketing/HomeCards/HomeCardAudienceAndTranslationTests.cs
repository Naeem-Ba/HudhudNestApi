using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using HudhudNestApi.Application.Common.Exceptions;
using HudhudNestApi.Application.Common.Interfaces;
using HudhudNestApi.Application.Listings.Translations;
using HudhudNestApi.Application.Marketing.HomeCards;
using HudhudNestApi.Application.Search.Interfaces;
using HudhudNestApi.Domain.Marketing.Entities;

namespace HudhudNestApi.Application.Tests.Marketing.HomeCards;

public sealed class HomeViewerTests
{
    [Fact]
    public void A_guest_is_never_an_office_or_an_agent_even_with_role_claims()
    {
        var v = HomeViewer.From(false, ["AgencyOwner", "Agent"]);
        Assert.False(v.SignedIn);
        Assert.False(v.IsOffice);
        Assert.False(v.IsAgent);
        Assert.Equal(0, v.Code);
    }

    [Theory]
    [InlineData("User", false, false)]
    [InlineData("AgencyOwner", true, false)]
    [InlineData("Agent", false, true)]
    [InlineData("AgencyAgent", false, true)]
    [InlineData("Admin", false, false)]
    public void Roles_decide_the_audience_class(string role, bool office, bool agent)
    {
        var v = HomeViewer.From(true, [role]);
        Assert.True(v.SignedIn);
        Assert.Equal(office, v.IsOffice);
        Assert.Equal(agent, v.IsAgent);
    }

    [Fact]
    public void Every_class_has_its_own_cache_code()
    {
        var codes = new[]
        {
            HomeViewer.From(false, null).Code,
            HomeViewer.From(true, ["User"]).Code,
            HomeViewer.From(true, ["AgencyOwner"]).Code,
            HomeViewer.From(true, ["Agent"]).Code,
            HomeViewer.From(true, ["AgencyOwner", "Agent"]).Code
        };
        Assert.Equal(codes.Length, codes.Distinct().Count());
    }
}

public sealed class HomeCardAudienceTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private static HomeCard Card(HomeCardAccountAudience audience)
    {
        var card = HomeCard.Create(Guid.NewGuid(), Now);
        card.UpdateContent(50, null, null, null, audience, HomeCardIntents.None, null, HomeCardBadge.Offer, null, false,
            [HomeCardTranslation.Create("ar", "عرض", "وصف", null)], null, Now);
        card.Publish(null, Now);
        return card;
    }

    private static bool Sees(HomeCardAccountAudience audience, HomeViewer viewer)
        => PromoRules.IsEligible(Card(audience), "ar", viewer, null, null, Now);

    private static readonly HomeViewer Guest = HomeViewer.From(false, null);
    private static readonly HomeViewer Member = HomeViewer.From(true, ["User"]);
    private static readonly HomeViewer Office = HomeViewer.From(true, ["User", "AgencyOwner"]);
    private static readonly HomeViewer Agent = HomeViewer.From(true, ["User", "AgencyAgent"]);

    [Fact]
    public void Offices_only_reaches_office_owners_and_nobody_else()
    {
        Assert.True(Sees(HomeCardAccountAudience.Offices, Office));
        Assert.False(Sees(HomeCardAccountAudience.Offices, Agent));
        Assert.False(Sees(HomeCardAccountAudience.Offices, Member));
        Assert.False(Sees(HomeCardAccountAudience.Offices, Guest));
    }

    [Fact]
    public void Agents_only_reaches_agents_and_nobody_else()
    {
        Assert.True(Sees(HomeCardAccountAudience.Agents, Agent));
        Assert.False(Sees(HomeCardAccountAudience.Agents, Office));
        Assert.False(Sees(HomeCardAccountAudience.Agents, Member));
        Assert.False(Sees(HomeCardAccountAudience.Agents, Guest));
    }

    [Fact]
    public void The_existing_audiences_behave_as_before()
    {
        Assert.True(Sees(HomeCardAccountAudience.Everyone, Guest));
        Assert.True(Sees(HomeCardAccountAudience.SignedIn, Office));
        Assert.False(Sees(HomeCardAccountAudience.SignedIn, Guest));
        Assert.True(Sees(HomeCardAccountAudience.Guests, Guest));
        Assert.False(Sees(HomeCardAccountAudience.Guests, Member));
    }

    [Fact]
    public void The_validator_accepts_the_new_audiences()
    {
        var validator = new SaveHomeCardCommandValidator(Options.Create(new HomeCardsOptions()));
        foreach (var audience in new[] { "Offices", "Agents", "offices" })
        {
            var body = new HomeCardUpsertRequest(10, null, null, null, audience, null, null, "None", null, false, [new HomeCardTranslationDto("ar", "t", "d", null)]);
            Assert.True(validator.Validate(new SaveHomeCardCommand(null, body, Guid.NewGuid(), null)).IsValid, audience);
        }
    }

    [Fact]
    public async Task A_campaign_for_offices_is_never_served_from_a_cache_built_for_someone_else()
    {
        var saved = new Mock<ISavedSearchRepository>();
        saved.Setup(x => x.GetByUserIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var reader = new FakeReader();
        var cards = new Mock<IHomeCardRepository>();
        cards.Setup(x => x.GetLiveAsync(It.IsAny<DateTime>(), It.IsAny<CancellationToken>())).ReturnsAsync([Card(HomeCardAccountAudience.Offices)]);
        var cache = new DictCache();
        var o = new HomeCardsOptions();

        GetHomeCardsQueryHandler HandlerFor(params string[] roles)
        {
            var u = new Mock<ICurrentUserService>();
            var signedIn = roles.Length > 0;
            u.SetupGet(x => x.IsAuthenticated).Returns(signedIn);
            u.SetupGet(x => x.UserId).Returns(signedIn ? Guid.NewGuid() : null);
            u.SetupGet(x => x.Roles).Returns(roles);
            return new GetHomeCardsQueryHandler(new HomeInterestResolver(saved.Object, reader, Options.Create(o)), reader, cards.Object, cache, u.Object,
                Options.Create(o), NullLogger<GetHomeCardsQueryHandler>.Instance);
        }

        var request = new GetHomeCardsQuery(new HomeCardsRequest { Language = "ar" });
        var office = await HandlerFor("User", "AgencyOwner").Handle(request, default);
        var member = await HandlerFor("User").Handle(request, default);
        var guest = await HandlerFor().Handle(request, default);

        Assert.Contains(office.Slides, s => s.Kind == "promo");
        Assert.DoesNotContain(member.Slides, s => s.Kind == "promo");
        Assert.DoesNotContain(guest.Slides, s => s.Kind == "promo");
    }
}

public sealed class HomeCardAutoTranslatorTests
{
    private static HomeCardTranslationDto Ar(string title = "عرض الشتاء", string desc = "خصم خاص", string? cta = null) => new("ar", title, desc, cta);
    private static HomeCardTranslationDto Auto(string lang) => new(lang, "", "", null, true);

    private static (HomeCardAutoTranslator Translator, Mock<ITranslationProvider> Provider) Rig(bool available = true)
        => RigWithBudget(available).Rig;

    private static ((HomeCardAutoTranslator Translator, Mock<ITranslationProvider> Provider) Rig, Mock<IListingTranslationStore> Budget) RigWithBudget(
        bool available = true, bool budgetLeft = true, long limit = 400_000)
    {
        var budget = new Mock<IListingTranslationStore>();
        budget.Setup(b => b.TryReserveBudgetAsync(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<long>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(budgetLeft);
        var options = new Mock<Microsoft.Extensions.Options.IOptionsMonitor<ListingTranslationOptions>>();
        options.SetupGet(o => o.CurrentValue).Returns(new ListingTranslationOptions { MonthlyCharacterLimit = limit });
        var provider = new Mock<ITranslationProvider>();
        provider.SetupGet(p => p.IsAvailable).Returns(available);
        provider.Setup(p => p.TranslateAsync(It.IsAny<IReadOnlyList<string>>(), "ar", It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<string> texts, string? _, string lang, CancellationToken _) =>
                TranslationBatchResult.Success(texts.Select(t => new TranslatedText($"[{lang}] {t}", "AR")).ToList()));
        return ((new HomeCardAutoTranslator(provider.Object, NullLogger<HomeCardAutoTranslator>.Instance, budget.Object, options.Object), provider), budget);
    }

    private static async Task<Dictionary<string, HomeCardTranslation>> Run(HomeCardAutoTranslator t, IReadOnlyList<HomeCardTranslationDto> requested, IReadOnlyCollection<HomeCardTranslation>? existing = null)
        => (await t.BuildAsync(requested, existing ?? [], default)).ToDictionary(x => x.Language);

    private static async Task<string[]> CodesOf(Func<Task> act)
    {
        var ex = await Assert.ThrowsAsync<ValidationException>(act);
        return ex.ErrorCodes.SelectMany(e => e.Value).ToArray();
    }

    [Fact]
    public async Task Automatic_languages_are_translated_from_the_arabic_text_and_marked_as_automatic()
    {
        var (translator, provider) = Rig();
        var result = await Run(translator, [Ar(cta: "اكتشف"), Auto("en"), Auto("de")]);

        Assert.Equal("[en] عرض الشتاء", result["en"].Title);
        Assert.Equal("[en] خصم خاص", result["en"].Description);
        Assert.Equal("[en] اكتشف", result["en"].CtaLabel);
        Assert.True(result["en"].IsAutoTranslated);
        Assert.NotNull(result["en"].SourceHash);
        Assert.Equal("[de] عرض الشتاء", result["de"].Title);
        Assert.False(result["ar"].IsAutoTranslated);
        provider.Verify(p => p.TranslateAsync(It.IsAny<IReadOnlyList<string>>(), "ar", "en", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Text_sent_for_an_automatic_language_is_ignored_and_a_manual_language_is_kept_as_typed()
    {
        var (translator, provider) = Rig();
        var result = await Run(translator, [Ar(), new HomeCardTranslationDto("en", "ignored", "ignored", null, true), new HomeCardTranslationDto("de", "Hallo", "Beschreibung", null)]);

        Assert.Equal("[en] عرض الشتاء", result["en"].Title);
        Assert.Equal("Hallo", result["de"].Title);
        Assert.False(result["de"].IsAutoTranslated);
        provider.Verify(p => p.TranslateAsync(It.IsAny<IReadOnlyList<string>>(), "ar", "de", It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task An_unchanged_arabic_source_is_not_translated_again()
    {
        var (translator, provider) = Rig();
        var first = await Run(translator, [Ar(), Auto("en")]);
        var stored = first.Values.Where(v => v.Language == "en").ToList();
        provider.Invocations.Clear();

        var second = await Run(translator, [Ar(), Auto("en")], stored);

        Assert.Equal("[en] عرض الشتاء", second["en"].Title);
        provider.Verify(p => p.TranslateAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_changed_arabic_source_is_translated_again()
    {
        var (translator, provider) = Rig();
        var first = await Run(translator, [Ar(), Auto("en")]);
        provider.Invocations.Clear();

        var second = await Run(translator, [Ar(title: "عرض الصيف"), Auto("en")], first.Values.Where(v => v.Language == "en").ToList());

        Assert.Equal("[en] عرض الصيف", second["en"].Title);
        provider.Verify(p => p.TranslateAsync(It.IsAny<IReadOnlyList<string>>(), "ar", "en", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_hand_edited_text_is_never_overwritten_by_an_old_translation()
    {
        var (translator, provider) = Rig();
        var stored = new[] { HomeCardTranslation.Create("en", "My own title", "My own text", null) };

        // The administrator switched this language back to automatic: it is translated, as asked.
        var result = await Run(translator, [Ar(), Auto("en")], stored);
        Assert.True(result["en"].IsAutoTranslated);
        Assert.Equal("[en] عرض الشتاء", result["en"].Title);

        // And a manual save of that language keeps exactly what was typed.
        provider.Invocations.Clear();
        var manual = await Run(translator, [Ar(), new HomeCardTranslationDto("en", "Typed", "Typed text", null)], stored);
        Assert.Equal("Typed", manual["en"].Title);
        Assert.False(manual["en"].IsAutoTranslated);
        provider.Verify(p => p.TranslateAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Without_a_provider_nothing_is_saved_and_the_language_is_named()
    {
        var (translator, _) = Rig(available: false);
        var codes = await CodesOf(() => translator.BuildAsync([Ar(), Auto("en"), Auto("tr")], [], default));
        Assert.Equal(["TRANSLATION_UNAVAILABLE:en", "TRANSLATION_UNAVAILABLE:tr"], codes);
    }

    [Fact]
    public async Task A_card_with_no_automatic_language_never_needs_a_provider()
    {
        var (translator, provider) = Rig(available: false);
        var result = await Run(translator, [Ar()]);
        Assert.Single(result);
        provider.Verify(p => p.TranslateAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Automatic_translation_needs_a_complete_arabic_text()
    {
        var (translator, _) = Rig();
        Assert.Equal(["TRANSLATION_NEEDS_ARABIC"], await CodesOf(() => translator.BuildAsync([Auto("en")], [], default)));
        Assert.Equal(["TRANSLATION_NEEDS_ARABIC"], await CodesOf(() => translator.BuildAsync([Ar(desc: " "), Auto("en")], [], default)));
    }

    [Fact]
    public async Task A_provider_failure_is_reported_per_language_and_saves_nothing()
    {
        var (translator, provider) = Rig();
        provider.Setup(p => p.TranslateAsync(It.IsAny<IReadOnlyList<string>>(), "ar", "de", It.IsAny<CancellationToken>()))
            .ReturnsAsync(TranslationBatchResult.Fail(TranslationFailureKind.QuotaExceeded));
        provider.Setup(p => p.TranslateAsync(It.IsAny<IReadOnlyList<string>>(), "ar", "tr", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("boom"));

        var codes = await CodesOf(() => translator.BuildAsync([Ar(), Auto("en"), Auto("de"), Auto("tr")], [], default));
        Assert.Equal(["TRANSLATION_FAILED:de", "TRANSLATION_FAILED:tr"], codes);
    }

    [Fact]
    public async Task A_translation_longer_than_the_card_allows_is_refused_not_cut()
    {
        var (translator, provider) = Rig();
        provider.Setup(p => p.TranslateAsync(It.IsAny<IReadOnlyList<string>>(), "ar", "de", It.IsAny<CancellationToken>()))
            .ReturnsAsync(TranslationBatchResult.Success([new TranslatedText(new string('x', HomeCard.TitleMaxLength + 1), null), new TranslatedText("ok", null)]));

        Assert.Equal(["TRANSLATION_TOO_LONG:de"], await CodesOf(() => translator.BuildAsync([Ar(), Auto("de")], [], default)));
    }

    [Fact]
    public async Task Arabic_can_never_be_automatic()
    {
        var (translator, provider) = Rig();
        var result = await Run(translator, [new HomeCardTranslationDto("ar", "عنوان", "وصف", null, true)]);
        Assert.False(result["ar"].IsAutoTranslated);
        Assert.Equal("عنوان", result["ar"].Title);
        provider.Verify(p => p.TranslateAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void The_source_hash_changes_with_any_arabic_field_and_ignores_surrounding_spaces()
    {
        var a = HomeCardAutoTranslator.SourceHashOf("t", "d", "c");
        Assert.Equal(a, HomeCardAutoTranslator.SourceHashOf(" t ", "d ", " c"));
        Assert.NotEqual(a, HomeCardAutoTranslator.SourceHashOf("t2", "d", "c"));
        Assert.NotEqual(a, HomeCardAutoTranslator.SourceHashOf("t", "d2", "c"));
        Assert.NotEqual(a, HomeCardAutoTranslator.SourceHashOf("t", "d", null));
    }

    [Fact]
    public void The_domain_keeps_the_automatic_marker_only_while_it_is_automatic()
    {
        var card = HomeCard.Create(Guid.NewGuid(), DateTime.UtcNow);
        card.UpdateContent(10, null, null, null, HomeCardAccountAudience.Everyone, HomeCardIntents.None, null, HomeCardBadge.None, null, false,
            [HomeCardTranslation.Create("ar", "a", "b", null), HomeCardTranslation.Create("en", "t", "d", null, true, "h")], null, DateTime.UtcNow);
        var en = card.Translations.Single(t => t.Language == "en");
        Assert.True(en.IsAutoTranslated);
        Assert.Equal("h", en.SourceHash);

        card.UpdateContent(10, null, null, null, HomeCardAccountAudience.Everyone, HomeCardIntents.None, null, HomeCardBadge.None, null, false,
            [HomeCardTranslation.Create("ar", "a", "b", null), HomeCardTranslation.Create("en", "typed", "d", null)], null, DateTime.UtcNow);
        Assert.False(card.Translations.Single(t => t.Language == "en").IsAutoTranslated);
        Assert.Null(card.Translations.Single(t => t.Language == "en").SourceHash);
    }

    [Fact]
    public async Task Every_provider_call_is_paid_from_the_monthly_budget_first_with_the_exact_characters()
    {
        var ((translator, provider), budget) = RigWithBudget(limit: 1234);
        await Run(translator, [Ar(title: "abc", desc: "defgh", cta: "ij"), Auto("en"), Auto("de")]);

        // 3 + 5 + 2 = 10 characters per language, two languages, against the configured limit.
        budget.Verify(b => b.TryReserveBudgetAsync(It.IsAny<string>(), 10, 1234, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        provider.Verify(p => p.TranslateAsync(It.IsAny<IReadOnlyList<string>>(), "ar", It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task When_the_monthly_budget_is_spent_nothing_is_sent_and_nothing_is_saved()
    {
        var ((translator, provider), budget) = RigWithBudget(budgetLeft: false);

        var codes = await CodesOf(() => translator.BuildAsync([Ar(), Auto("en"), Auto("tr")], [], default));

        Assert.Equal(["TRANSLATION_QUOTA:en", "TRANSLATION_QUOTA:tr"], codes);
        provider.Verify(p => p.TranslateAsync(It.IsAny<IReadOnlyList<string>>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        budget.Verify(b => b.TryReserveBudgetAsync(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<long>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task An_unchanged_source_and_a_missing_provider_do_not_touch_the_budget()
    {
        var ((translator, _), budget) = RigWithBudget();
        var first = await Run(translator, [Ar(), Auto("en")]);
        budget.Invocations.Clear();
        await Run(translator, [Ar(), Auto("en")], first.Values.Where(v => v.Language == "en").ToList());

        var ((noProvider, _), budget2) = RigWithBudget(available: false);
        await CodesOf(() => noProvider.BuildAsync([Ar(), Auto("en")], [], default));

        budget.Verify(b => b.TryReserveBudgetAsync(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<long>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        budget2.Verify(b => b.TryReserveBudgetAsync(It.IsAny<string>(), It.IsAny<long>(), It.IsAny<long>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
