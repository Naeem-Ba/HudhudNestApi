using HudhudNestApi.Application.Locations;
using Xunit;

namespace HudhudNestApi.Application.Tests.Locations;

public sealed class LocationTextNormalizerTests
{
    [Theory]
    [InlineData("المزّة", "مزه")]          // diacritics, ة -> ه, definite article dropped
    [InlineData("المزة", "مزه")]
    [InlineData("  أبو   رمانة ", "ابو رمانه")]
    [InlineData("آمنة", "امنه")]
    [InlineData("Al-Mazzeh", "mazzeh")]
    [InlineData("al mazzeh", "mazzeh")]
    [InlineData("Straße", "strasse")]
    [InlineData("Köln", "koln")]
    [InlineData("حي ١٢", "حي 12")]
    public void Normalize_FoldsSpellingVariants(string input, string expected) =>
        Assert.Equal(expected, LocationTextNormalizer.Normalize(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("---")]
    public void Normalize_EmptyInputsGiveEmpty(string? input) =>
        Assert.Equal(string.Empty, LocationTextNormalizer.Normalize(input));

    [Theory]
    [InlineData("محافظة دمشق", "دمشق")]
    [InlineData("Damascus Governorate", "damascus")]
    [InlineData("Aleppo Governorate", "aleppo")]
    [InlineData("Bezirk Mitte", "mitte")]
    public void NormalizeCore_DropsDescriptiveWords(string input, string expected) =>
        Assert.Equal(expected, LocationTextNormalizer.NormalizeCore(input));

    [Fact]
    public void NormalizeCore_KeepsTheNameWhenOnlyDescriptiveWordsRemain() =>
        Assert.Equal("district", LocationTextNormalizer.NormalizeCore("District"));

    [Fact]
    public void Similarity_IsOneForSameNameInDifferentSpellings() =>
        Assert.Equal(1, LocationTextNormalizer.Similarity("شارع بغداد", "بغداد"));

    [Fact]
    public void Similarity_IsHighForOneLetterTypoAndLowForDifferentNames()
    {
        Assert.True(LocationTextNormalizer.Similarity("Baghdad Street", "Bagdad Street") > 0.8);
        Assert.True(LocationTextNormalizer.Similarity("Baghdad", "Hamra") < 0.4);
    }

    [Theory]
    [InlineData("حلب", "ar")]
    [InlineData("Aleppo", "en")]
    [InlineData("Köln", "de")]
    [InlineData("Aleppo حلب", null)]
    [InlineData("Şişli", "tr")]
    [InlineData("Iğdır", "tr")]
    [InlineData("İstanbul", "tr")]
    [InlineData("Üsküdar", "de")]
    public void GuessLanguage_FollowsTheScript(string input, string? expected) =>
        Assert.Equal(expected, LocationTextNormalizer.GuessLanguage(input));

    [Fact]
    public void BuildSearchText_JoinsDistinctNames() =>
        Assert.Equal("مزه mazzeh", LocationTextNormalizer.BuildSearchText("المزة", "Mazzeh", "Al-Mazzeh", null, "مزة"));

    [Theory(DisplayName = "HasArabicLetters spots an Arabic spelling stored where a Latin name belongs")]
    [InlineData("جديدة عرطوز", true)]
    [InlineData("Jdeidet Artouz", false)]
    [InlineData("Şam Kırsalı", false)]
    [InlineData("Damascus دمشق", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void HasArabicLetters_FollowsTheScript(string? input, bool expected) =>
        Assert.Equal(expected, LocationTextNormalizer.HasArabicLetters(input));

    [Fact]
    public void EscapeLike_EscapesWildcards() =>
        Assert.Equal("100\\%\\_a\\\\b", LocationTextNormalizer.EscapeLike("100%_a\\b"));

    [Theory(DisplayName = "Turkish place names match however they are typed (dotted/dotless I, Turkish letters or plain ASCII)")]
    [InlineData("İstanbul", "istanbul")]
    [InlineData("ISTANBUL", "istanbul")]
    [InlineData("Iğdır", "igdir")]
    [InlineData("IĞDIR", "igdir")]
    [InlineData("Şişli", "sisli")]
    [InlineData("ŞİŞLİ", "sisli")]
    [InlineData("Çankaya", "cankaya")]
    [InlineData("Güneş", "gunes")]
    [InlineData("Çağrı", "cagri")]
    [InlineData("Üsküdar", "uskudar")]
    public void Normalize_FoldsTurkish(string input, string expected) =>
        Assert.Equal(expected, LocationTextNormalizer.Normalize(input));
}
