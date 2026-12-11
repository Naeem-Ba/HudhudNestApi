using HudhudNestApi.Application.Listings.Translations.Quality;
using Xunit;

namespace HudhudNestApi.Application.Tests.Listings.Quality;

/// <summary>
/// The S1 guardian is LOG-ONLY, but its classification is the evidence on which the display policy will be decided, so the
/// rules are pinned here: what is a name, what is a foreign word, what is not settled. Texts are synthetic.
/// </summary>
[Trait("Feature", "TranslationQuality")]
public sealed class TranslationQualityInspectorTests
{
    private static readonly TranslationQualityInspector Inspector = new();

    private static QualityReport Inspect(string text, string target) => Inspector.Inspect(text, target);

    // ── The ten edge cases of plan section 19-B ─────────────────────────────────

    [Fact(DisplayName = "B1: one unknown foreign WORD (vocabulary) in Arabic text is unresolved, not a name")]
    public void B1_OneForeignWord_IsUnresolved()
    {
        var r = Inspect("شقة واسعة مع balcony كبير", "ar");
        Assert.Equal(FieldQuality.Failed, r.Quality);
        Assert.True(r.WouldFallback);
    }

    [Fact(DisplayName = "B1: one short Latin token with no evidence at all is NOT assumed correct because it is short")]
    public void B1_UnknownShortToken_IsNotCleanForArabicReader()
    {
        var r = Inspect("شقة واسعة zorbo في المزة", "ar");
        Assert.Equal(FieldQuality.NeedsReview, r.Quality);
        Assert.True(r.WouldFallback);
    }

    [Fact(DisplayName = "B2: two foreign words (capitalised phrase with vocabulary) are not Clean and would fall back")]
    public void B2_TwoForeignWords_NotClean()
    {
        var r = Inspect("شقة واسعة مع غرفة Master Bedroom كبيرة", "ar");
        Assert.NotEqual(FieldQuality.Clean, r.Quality);
        Assert.True(r.WouldFallback);
    }

    [Fact(DisplayName = "B2: two lower-case foreign words are unresolved")]
    public void B2_TwoLowercaseForeignWords_Unresolved()
    {
        var r = Inspect("شقة واسعة مع sea view جميل", "ar");
        Assert.Equal(FieldQuality.Failed, r.Quality);
    }

    [Theory(DisplayName = "B3: a proper name next to a cue is kept as a likely name (review), not a failure and not 'translated'")]
    [InlineData("شقة قرب Al Noor في دمشق", "ar")]
    [InlineData("شقة للبيع عبر مكتب Al Noor Real Estate", "ar")]
    [InlineData("Wohnung in der Nähe von مكتب النور", "de")]
    public void B3_ProperNameWithCue_IsPartial(string text, string target)
    {
        var r = Inspect(text, target);
        Assert.Equal(FieldQuality.Partial, r.Quality);
        Assert.False(r.WouldFallback);
    }

    [Fact(DisplayName = "B4: a COMMON capitalised word is not a name just because it starts with a capital")]
    public void B4_CommonCapitalisedWord_IsNotAName()
    {
        var r = Inspect("شقة Modern في المزة", "ar");
        Assert.Equal(FieldQuality.Failed, r.Quality);
        Assert.DoesNotContain(r.Findings, f => f.Class == SegmentClass.LikelyName);
    }

    [Fact(DisplayName = "B4: a capitalised word at the start of a clause without any cue is not assumed to be a name")]
    public void B4_ClauseInitialCapital_NotAssumedName()
    {
        var r = Inspect("شقة واسعة. Zorbo جميلة", "ar");
        Assert.DoesNotContain(r.Findings, f => f.Class == SegmentClass.LikelyName);
        Assert.True(r.WouldFallback);
    }

    [Theory(DisplayName = "B5: an Arabic place inside a Latin text: next to a cue it is a likely name; with no cue it is unsettled; Arabic phrases are unresolved")]
    [InlineData("Furnished apartment in المزة", "en", FieldQuality.Partial)]
    [InlineData("Apartment المزة", "en", FieldQuality.NeedsReview)]
    [InlineData("Apartment with حديقة جميلة جداً في المدينة", "en", FieldQuality.Failed)]
    public void B5_ArabicSegmentInLatinText(string text, string target, FieldQuality expected)
        => Assert.Equal(expected, Inspect(text, target).Quality);

    [Fact(DisplayName = "B6: acronyms are protected; a mixed-case brand-like token is not silently accepted")]
    public void B6_AcronymsAndBrands()
    {
        Assert.Equal(FieldQuality.Clean, Inspect("شقة فيها TV و A/C", "ar").Quality);
        Assert.NotEqual(FieldQuality.Clean, Inspect("شقة فيها WiFi مجاني", "ar").Quality);
    }

    [Fact(DisplayName = "B7: a very short, low-confidence token is unsettled, never 'correct because short'")]
    public void B7_ShortLowConfidence_IsUnsettled()
    {
        var r = Inspect("شقة xyz", "ar");
        Assert.Equal(FieldQuality.NeedsReview, r.Quality);
        Assert.All(r.Findings.Where(f => f.Class == SegmentClass.Uncertain), f => Assert.True(f.Confidence <= 0.4));
    }

    [Fact(DisplayName = "B8: numbers, links, e-mail addresses and phone numbers inside mixed text are protected and never a problem")]
    public void B8_NumbersLinksEmails_Protected()
    {
        var r = Inspect("شقة 3 غرف 120 م2 اتصل +963 944 123 456 أو info@example.com https://example.com/x", "ar");
        Assert.Equal(FieldQuality.Clean, r.Quality);
        Assert.Contains(r.Findings, f => f.Class == SegmentClass.Protected);
    }

    [Fact(DisplayName = "B9: the same text is judged independently per target language")]
    public void B9_SameTextDifferentTargets()
    {
        const string text = "Furnished apartment in المزة";
        Assert.Equal(FieldQuality.Partial, Inspect(text, "en").Quality);   // Arabic place after a cue
        Assert.Equal(FieldQuality.Failed, Inspect(text, "ar").Quality);    // English words for an Arabic reader
        Assert.Equal(FieldQuality.Failed, Inspect(text, "de").Quality);    // English words for a German reader
    }

    // ── Core behaviour ──────────────────────────────────────────────────────────

    [Theory(DisplayName = "Text entirely in the reader's language is Clean")]
    [InlineData("شقة مفروشة في المزة قرب الجامعة", "ar")]
    [InlineData("Furnished apartment close to the metro station with a balcony", "en")]
    [InlineData("Helle Wohnung mit Balkon und Aufzug im dritten Stock", "de")]
    [InlineData("Eşyalı daire merkezi konumda geniş ve temiz", "tr")]
    public void PureTexts_AreClean(string text, string target)
        => Assert.Equal(FieldQuality.Clean, Inspect(text, target).Quality);

    [Theory(DisplayName = "Text in another language than the reader's is not Clean (the original shown raw)")]
    [InlineData("Furnished apartment close to the metro station with a balcony", "ar")]
    [InlineData("شقة مفروشة في المزة قرب الجامعة", "en")]
    [InlineData("Helle Wohnung mit Balkon und Aufzug im dritten Stock", "en")]
    [InlineData("Helle Wohnung mit Balkon und Aufzug im dritten Stock", "tr")]
    public void WholeOtherLanguage_IsFailed(string text, string target)
        => Assert.Equal(FieldQuality.Failed, Inspect(text, target).Quality);

    [Theory(DisplayName = "Loan words shared by Latin-script languages never mark a word as foreign")]
    [InlineData("Apartment near the metro station and a hotel", "en")]
    [InlineData("Wohnung in der Villa mit Balkon und Aufzug", "de")]
    public void SharedLoanwords_AreNeutral(string text, string target)
        => Assert.Equal(FieldQuality.Clean, Inspect(text, target).Quality);

    [Fact(DisplayName = "An English phrase inside German text (same script) is found through the word lists")]
    public void EnglishPhraseInGerman_IsFound()
    {
        var r = Inspect("Helle Wohnung mit Balkon und Aufzug, ruhige Lage, modern apartment", "de");
        Assert.True(r.WouldFallback);
    }

    [Fact(DisplayName = "Empty text is Clean and findings carry positions only, never the text")]
    public void EmptyAndNoText()
    {
        Assert.Equal(FieldQuality.Clean, Inspect("   ", "en").Quality);
        var r = Inspect("شقة واسعة مع balcony كبير", "ar");
        var json = r.ToDetailsJson(1, "original");
        Assert.DoesNotContain("balcony", json);
        Assert.DoesNotContain("شقة", json);
        Assert.Contains("\"c\":\"foreign\"", json);
    }

    [Fact(DisplayName = "The inspector never modifies its input and is deterministic")]
    public void Deterministic_DoesNotChangeInput()
    {
        const string text = "Wohnung in المزة near Al Noor Office, +963 11 123 4567";
        var a = Inspect(text, "en");
        var b = Inspect(text, "en");
        Assert.Equal(a.Quality, b.Quality);
        Assert.Equal(a.Findings.Count, b.Findings.Count);
        Assert.Equal("Wohnung in المزة near Al Noor Office, +963 11 123 4567", text);
    }

    [Fact(DisplayName = "The memo judges a text once per rules version and glossary version")]
    public void Memo_JudgesOnce()
    {
        var inspector = new TranslationQualityInspector();
        Assert.True(inspector.Evaluate("شقة واسعة مع balcony", "ar", 1, 0).Computed);
        Assert.False(inspector.Evaluate("شقة واسعة مع balcony", "ar", 1, 0).Computed);
        Assert.True(inspector.Evaluate("شقة واسعة مع balcony", "ar", 2, 0).Computed);  // rules version changed
        Assert.True(inspector.Evaluate("شقة واسعة مع balcony", "en", 1, 0).Computed);  // other reader language
    }

    [Fact(DisplayName = "Pathological input does not throw")]
    public void Pathological_DoesNotThrow()
    {
        var text = string.Concat(Enumerable.Repeat("1-", 5000)) + new string('أ', 6000);
        var r = Inspect(text, "en");
        Assert.NotNull(r);
        Inspect(new string('́', 3000), "ar");
    }
}
