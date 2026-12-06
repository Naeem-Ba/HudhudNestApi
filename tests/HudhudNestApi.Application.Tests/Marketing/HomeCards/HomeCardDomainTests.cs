using HudhudNestApi.Domain.Common.Exceptions;
using HudhudNestApi.Domain.Marketing.Entities;

namespace HudhudNestApi.Application.Tests.Marketing.HomeCards;

public sealed class HomeCardDomainTests
{
    private static readonly DateTime Now = new(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Admin = Guid.NewGuid();

    internal static HomeCard Card(
        DateTime? start = null, DateTime? end = null, bool cta = false, string? link = null,
        params (string Lang, string Title, string Desc, string? Cta)[] texts)
    {
        var card = HomeCard.Create(Admin, Now);
        var list = (texts.Length == 0 ? [("ar", "عنوان", "وصف", null)] : texts)
            .Select(t => HomeCardTranslation.Create(t.Lang, t.Title, t.Desc, t.Cta)).ToList();
        card.UpdateContent(50, start, end, null, HomeCardAccountAudience.Everyone, HomeCardIntents.None, null,
            HomeCardBadge.None, link, cta, list, Admin, Now);
        return card;
    }

    [Fact]
    public void A_new_card_is_a_draft_and_is_never_live()
    {
        var card = Card();
        Assert.Equal(HomeCardStatus.Draft, card.Status);
        Assert.Equal(HomeCardEffectiveStatus.Draft, card.EffectiveStatus(Now));
        Assert.False(card.IsLive(Now));
    }

    [Fact]
    public void Publish_needs_arabic()
    {
        var card = Card(texts: ("en", "T", "D", null));
        var ex = Assert.Throws<HomeCardNotPublishableException>(() => card.Publish(Admin, Now));
        Assert.Contains("ARABIC_REQUIRED", ex.Problems);
    }

    [Fact]
    public void Publish_names_every_incomplete_language()
    {
        var card = Card(texts: [("ar", "T", "D", null), ("en", "T", "", null), ("de", "", "D", null)]);
        var ex = Assert.Throws<HomeCardNotPublishableException>(() => card.Publish(Admin, Now));
        Assert.Contains("LANGUAGE_INCOMPLETE:en", ex.Problems);
        Assert.Contains("LANGUAGE_INCOMPLETE:de", ex.Problems);
        Assert.DoesNotContain("LANGUAGE_INCOMPLETE:ar", ex.Problems);
    }

    [Fact]
    public void A_button_needs_a_link_and_a_label_in_every_language()
    {
        var card = Card(cta: true, link: null, texts: [("ar", "T", "D", "افتح"), ("en", "T", "D", null)]);
        var ex = Assert.Throws<HomeCardNotPublishableException>(() => card.Publish(Admin, Now));
        Assert.Contains("CTA_REQUIRES_LINK", ex.Problems);
        Assert.Contains("CTA_LABEL_MISSING:en", ex.Problems);
    }

    [Fact]
    public void Schedule_must_end_after_it_starts_and_not_already_be_over()
    {
        var reversed = Card(start: Now.AddDays(2), end: Now.AddDays(1));
        Assert.Contains("SCHEDULE_END_BEFORE_START", Assert.Throws<HomeCardNotPublishableException>(() => reversed.Publish(Admin, Now)).Problems);

        var over = Card(end: Now.AddMinutes(-1));
        Assert.Contains("SCHEDULE_ALREADY_ENDED", Assert.Throws<HomeCardNotPublishableException>(() => over.Publish(Admin, Now)).Problems);
    }

    [Fact]
    public void Status_follows_the_dates_without_any_job()
    {
        var card = Card(start: Now.AddHours(1), end: Now.AddHours(5));
        card.Publish(Admin, Now);

        Assert.Equal(HomeCardEffectiveStatus.Scheduled, card.EffectiveStatus(Now));
        Assert.False(card.IsLive(Now));
        Assert.Equal(HomeCardEffectiveStatus.Published, card.EffectiveStatus(Now.AddHours(2)));
        Assert.True(card.IsLive(Now.AddHours(2)));
        Assert.Equal(HomeCardEffectiveStatus.Expired, card.EffectiveStatus(Now.AddHours(5)));
        Assert.False(card.IsLive(Now.AddHours(5)));
    }

    [Fact]
    public void Pause_stops_it_at_once_and_it_can_be_published_again()
    {
        var card = Card();
        card.Publish(Admin, Now);
        Assert.True(card.IsLive(Now));

        card.Pause(Admin, Now);
        Assert.False(card.IsLive(Now));
        Assert.Equal(HomeCardEffectiveStatus.Paused, card.EffectiveStatus(Now));

        card.Publish(Admin, Now);
        Assert.True(card.IsLive(Now));
    }

    [Fact]
    public void Only_a_published_card_can_be_paused()
        => Assert.Throws<DomainException>(() => Card().Pause(Admin, Now));

    [Fact]
    public void An_archived_card_cannot_be_edited_or_published_until_it_is_unarchived_as_a_draft()
    {
        var card = Card();
        card.Publish(Admin, Now);
        card.Archive(Admin, Now);

        Assert.False(card.IsLive(Now));
        Assert.Throws<DomainException>(() => card.Publish(Admin, Now));
        Assert.Throws<DomainException>(() => card.UpdateContent(1, null, null, null, HomeCardAccountAudience.Everyone, HomeCardIntents.None, null,
            HomeCardBadge.None, null, false, [HomeCardTranslation.Create("ar", "a", "b", null)], Admin, Now));

        card.Unarchive(Admin, Now);
        Assert.Equal(HomeCardStatus.Draft, card.Status);
        Assert.False(card.IsLive(Now));
    }

    [Fact]
    public void A_visible_card_cannot_be_deleted_but_a_draft_or_archived_one_can()
    {
        var live = Card();
        live.Publish(Admin, Now);
        Assert.Throws<HomeCardDeleteBlockedException>(() => live.SoftDelete(Admin, Now));
        live.Pause(Admin, Now);
        Assert.Throws<HomeCardDeleteBlockedException>(() => live.SoftDelete(Admin, Now));
        live.Archive(Admin, Now);
        live.SoftDelete(Admin, Now);
        Assert.True(live.IsDeleted);

        var draft = Card();
        draft.SoftDelete(Admin, Now);
        Assert.True(draft.IsDeleted);
    }

    [Fact]
    public void Content_is_clamped_and_cleaned()
    {
        var card = HomeCard.Create(Admin, Now);
        card.UpdateContent(999, null, null, "  ", HomeCardAccountAudience.Guests, HomeCardIntents.Sale | HomeCardIntents.Rent, [3, 3, -1, 0, 1],
            HomeCardBadge.Offer, "  ", false, [HomeCardTranslation.Create("ar", "a", "b", null)], Admin, Now);

        Assert.Equal(HomeCard.MaxPriority, card.Priority);
        Assert.Equal(HomeCard.DefaultTimeZone, card.TimeZoneId);
        Assert.Equal([1, 3], card.TargetGovernorateIds);
        Assert.Null(card.LinkUrl);
    }

    [Fact]
    public void Editing_replaces_languages_without_duplicating()
    {
        var card = Card(texts: [("ar", "a", "b", null), ("en", "c", "d", null)]);
        card.UpdateContent(1, null, null, null, HomeCardAccountAudience.Everyone, HomeCardIntents.None, null, HomeCardBadge.None, null, false,
            [HomeCardTranslation.Create("ar", "new", "text", null)], Admin, Now);

        var only = Assert.Single(card.Translations);
        Assert.Equal("new", only.Title);
    }

    // ── links ──────────────────────────────────────────────────────────────────────

    private static readonly string[] Hosts = ["hudhudnest.com"];

    [Theory]
    [InlineData("/search?type=rent")]
    [InlineData("/landing")]
    [InlineData("/property/3f2b?x=1#top")]
    public void Internal_paths_are_accepted(string link)
    {
        Assert.True(HomeCardLink.TryNormalize(link, Hosts, out var normalized, out var external));
        Assert.Equal(link, normalized);
        Assert.False(external);
    }

    [Theory]
    [InlineData("//evil.com")]
    [InlineData("/\\evil.com")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,x")]
    [InlineData("http://hudhudnest.com/x")]
    [InlineData("https://evil.com/x")]
    [InlineData("https://hudhudnest.com.evil.com/x")]
    [InlineData("https://user:pw@hudhudnest.com/x")]
    [InlineData("https://hudhudnest.com:8443/x")]
    [InlineData("/api/admin/users")]
    [InlineData("/admin")]
    [InlineData("/auth/login")]
    [InlineData("/a/../../etc")]
    [InlineData("/has space")]
    [InlineData("/x\u0001y")]
    [InlineData("")]
    [InlineData("search")]
    public void Unsafe_or_foreign_links_are_refused(string link)
        => Assert.False(HomeCardLink.TryNormalize(link, Hosts, out _, out _));

    [Fact]
    public void An_allowlisted_https_host_and_its_subdomains_are_accepted_and_marked_external()
    {
        Assert.True(HomeCardLink.TryNormalize("https://hudhudnest.com/offer", Hosts, out _, out var external));
        Assert.True(external);
        Assert.True(HomeCardLink.TryNormalize("https://blog.hudhudnest.com/offer", Hosts, out _, out _));
    }

    [Fact]
    public void A_link_longer_than_the_limit_is_refused()
        => Assert.False(HomeCardLink.TryNormalize("/" + new string('a', HomeCard.LinkMaxLength), Hosts, out _, out _));
}
