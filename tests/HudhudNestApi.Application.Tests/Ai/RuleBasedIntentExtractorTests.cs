using HudhudNestApi.Application.Ai.Intent;
using HudhudNestApi.Domain.Enums;

namespace HudhudNestApi.Application.Tests.Ai;

public sealed class RuleBasedIntentExtractorTests
{
    private readonly RuleBasedIntentExtractor _extractor = new();

    [Fact]
    public void Syrian_rent_request_with_place_rooms_and_budget()
    {
        var i = _extractor.Extract("بدي شقة للإيجار بالمزة 3 غرف تحت 500 دولار");
        Assert.Equal(AiIntentKind.Search, i.Kind);
        Assert.Equal(ListingType.ForRent, i.ListingType);
        Assert.Equal("apartment", i.PropertyTypeCode);
        Assert.Equal("مزه", i.PlaceCandidates[0]);
        Assert.True(i.PlaceMarked);
        Assert.Equal(3, i.MinRooms);
        Assert.Null(i.MinPrice);
        Assert.Equal(500m, i.MaxPrice);
        Assert.Equal("USD", i.CurrencyCode);
        Assert.False(i.CurrencyGuessed);
    }

    [Fact]
    public void Msa_price_range_shares_the_unit_written_once()
    {
        var i = _extractor.Extract("شقة للبيع في دمشق بسعر بين 50 و 80 ألف دولار");
        Assert.Equal(ListingType.ForSale, i.ListingType);
        Assert.Equal(["دمشق"], i.PlaceCandidates);
        Assert.Equal(50_000m, i.MinPrice);
        Assert.Equal(80_000m, i.MaxPrice);
    }

    [Theory]
    [InlineData("فيلا للبيع فيها مصعد ومو أرضي")]
    [InlineData("شقة غير أرضي")]
    [InlineData("not ground floor apartment in Damascus")]
    [InlineData("kiralık daire zemin kat olmasın")]
    public void Negated_ground_floor_means_from_the_first_floor(string text)
    {
        var i = _extractor.Extract(text);
        Assert.Equal(1, i.FloorFrom);
        Assert.Null(i.FloorTo);
    }

    [Fact]
    public void Ground_floor_without_negation_is_floor_zero()
    {
        var i = _extractor.Extract("شقة أرضية للإيجار");
        Assert.Equal(0, i.FloorFrom);
        Assert.Equal(0, i.FloorTo);
    }

    [Fact]
    public void Ordinal_floor_and_descriptor_keyword()
    {
        var i = _extractor.Extract("شقة مفروشة للإيجار باللاذقية الطابق الثالث");
        Assert.Equal(3, i.FloorFrom);
        Assert.Equal(3, i.FloorTo);
        Assert.Contains("مفروش", i.Keywords);
    }

    [Fact]
    public void German_request()
    {
        var i = _extractor.Extract("Wohnung zur Miete in Damaskus 3 Zimmer bis 400 Euro");
        Assert.Equal(ListingType.ForRent, i.ListingType);
        Assert.Equal("apartment", i.PropertyTypeCode);
        Assert.Equal(["damaskus"], i.PlaceCandidates);
        Assert.Equal(3, i.MinRooms);
        Assert.Equal(400m, i.MaxPrice);
        Assert.Equal("EUR", i.CurrencyCode);
    }

    [Fact]
    public void English_request_with_symbol_currency_and_feature()
    {
        var i = _extractor.Extract("apartment for rent in Homs 2 bedrooms under $300 with elevator");
        Assert.Equal(ListingType.ForRent, i.ListingType);
        Assert.Equal(["homs"], i.PlaceCandidates);
        Assert.Equal(2, i.MinRooms);
        Assert.Equal(300m, i.MaxPrice);
        Assert.Equal("USD", i.CurrencyCode);
        Assert.True(i.HasElevator);
    }

    [Fact]
    public void Turkish_request_with_plus_one_rooms_and_bin()
    {
        var i = _extractor.Extract("satılık daire Şam 3+1 100 bin dolar");
        Assert.Equal(ListingType.ForSale, i.ListingType);
        Assert.Equal("apartment", i.PropertyTypeCode);
        Assert.Equal(3, i.MinRooms);
        Assert.Equal(100_000m, i.MaxPrice);
        Assert.Equal("USD", i.CurrencyCode);
    }

    [Theory]
    [InlineData("cheapest villa for sale in Latakia")]
    [InlineData("أرخص شقة بحلب")]
    [InlineData("en ucuz kiralık daire")]
    public void Cheapest_sorts_by_price_ascending(string text)
    {
        var i = _extractor.Extract(text);
        Assert.Equal("Price", i.SortBy);
        Assert.False(i.SortDescending);
    }

    [Fact]
    public void Arabic_indic_digits_are_read()
    {
        var i = _extractor.Extract("شقة ٣ غرف بـ ٥٠٠٠٠ دولار");
        Assert.Equal(3, i.MinRooms);
        Assert.Equal(50_000m, i.MaxPrice);
    }

    [Theory]
    [InlineData("بيت للإيجار بجرمانا بحدود مليون ونص ليرة بالشهر", 1_500_000, "SYP")]
    [InlineData("شقة للبيع بمليون دولار", 1_000_000, "USD")]
    [InlineData("شقة ب 200 مليون ليرة", 200_000_000, "SYP")]
    public void Spoken_amounts(string text, int max, string currency)
    {
        var i = _extractor.Extract(text);
        Assert.Equal(max, i.MaxPrice);
        Assert.Equal(currency, i.CurrencyCode);
        Assert.DoesNotContain(i.PlaceCandidates, c => c.Contains("مليون", StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_currency_is_a_visible_guess()
    {
        var i = _extractor.Extract("شقة بـ 2 مليون ونص");
        Assert.Equal(2_500_000m, i.MaxPrice);
        Assert.Equal("SYP", i.CurrencyCode);
        Assert.True(i.CurrencyGuessed);
    }

    [Theory]
    [InlineData("studio for rent 40-60 m2", 40, 60)]
    [InlineData("شقة مساحة بين 100 و 150 متر", 100, 150)]
    public void Area_ranges(string text, int min, int max)
    {
        var i = _extractor.Extract(text);
        Assert.Equal(min, i.MinArea);
        Assert.Equal(max, i.MaxArea);
        Assert.Null(i.MinPrice);
        Assert.Null(i.MaxPrice);
    }

    [Fact]
    public void Area_at_least()
    {
        var i = _extractor.Extract("محل للإيجار مساحة أكثر من 100 متر");
        Assert.Equal("shop", i.PropertyTypeCode);
        Assert.Equal(100m, i.MinArea);
        Assert.Empty(i.PlaceCandidates);
    }

    [Fact]
    public void Two_word_place_is_tried_first()
    {
        var i = _extractor.Extract("شقة بباب توما 2 غرف");
        Assert.Equal("باب توما", i.PlaceCandidates[0]);
        Assert.Equal(2, i.MinRooms);
    }

    [Fact]
    public void Generic_home_word_does_not_force_a_property_type()
    {
        Assert.Null(_extractor.Extract("بيت للإيجار بجرمانا").PropertyTypeCode);
        Assert.Null(_extractor.Extract("Haus zu kaufen in Aleppo").PropertyTypeCode);
    }

    [Theory]
    [InlineData("مرحبا")]
    [InlineData("hello")]
    [InlineData("merhaba")]
    public void Greetings_are_help(string text) => Assert.Equal(AiIntentKind.Help, _extractor.Extract(text).Kind);

    [Theory]
    [InlineData("كم سعر بيتي؟")]
    [InlineData("What is my apartment worth")]
    [InlineData("Was ist meine Wohnung wert")]
    public void Own_property_value_questions_are_valuation(string text)
        => Assert.Equal(AiIntentKind.Valuation, _extractor.Extract(text).Kind);

    [Fact]
    public void Language_request_alone_is_not_a_search()
    {
        var i = _extractor.Extract("answer in english please");
        Assert.Equal("en", i.RequestedLanguage);
        Assert.NotEqual(AiIntentKind.Search, i.Kind);
        Assert.Empty(i.PlaceCandidates);
    }

    [Fact]
    public void Short_follow_up_is_a_refinement()
    {
        var i = _extractor.Extract("وبدي مع بلكون");
        Assert.True(i.IsRefinement);
        Assert.True(i.HasBalcony);
        Assert.Empty(i.PlaceCandidates);
    }

    [Fact]
    public void Very_long_input_is_bounded_and_does_not_throw()
    {
        var i = _extractor.Extract(string.Join(' ', Enumerable.Repeat("شقة 1234567 في دمشق", 500)));
        Assert.True(i.PlaceCandidates.Count <= 6);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("!!!")]
    [InlineData("؟؟؟")]
    public void Junk_is_unclear_not_a_search(string text)
        => Assert.NotEqual(AiIntentKind.Search, _extractor.Extract(text).Kind);

    [Fact]
    public void Markup_is_only_ever_a_place_guess_for_the_catalog()
    {
        // Unknown words may still be tried against the location catalog; with nothing resolved the filter is
        // empty and the handler asks for details instead of searching.
        var i = _extractor.Extract("<script>alert(1)</script>");
        Assert.Null(i.ListingType);
        Assert.Null(i.PropertyTypeCode);
        Assert.False(i.PlaceMarked);
        Assert.All(i.PlaceCandidates, c => Assert.DoesNotContain("<", c, StringComparison.Ordinal));
    }
}
