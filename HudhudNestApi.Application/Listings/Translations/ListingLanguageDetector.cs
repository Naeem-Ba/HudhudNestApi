namespace HudhudNestApi.Application.Listings.Translations;

/// <summary>
/// Cheap, deterministic source-language guess for listing text, so the provider is never called for text
/// that is already in the requested language. Script decides Arabic vs Latin (reliable even for short
/// titles); German vs English vs Turkish is decided by stop-words, a few listing words and letters that only
/// one of the languages uses, and returns <see cref="Latin"/> when it cannot be sure (the provider's own
/// detection then settles it, once, and the answer is stored). Mixed or non-letter text returns null: no
/// automatic translation.
///
/// Turkish specifics: ğ, ı, ş and İ occur in no other supported language, so they are strong evidence; ç is
/// weaker (French loanwords); ö and ü are shared with German and therefore count for German only when a
/// real German word or ä/ß is present as well. Words are lower-cased with the Turkish rule (I→ı, İ→i)
/// before the Turkish word list is consulted, so "KİRALIK" and "KIRALIK" both match "kiralık".
/// </summary>
public static class ListingLanguageDetector
{
    /// <summary>Latin script, German vs English undecided.</summary>
    public const string Latin = "latin";

    private static readonly HashSet<string> German = new(StringComparer.Ordinal)
    {
        "der","die","das","und","ist","mit","für","fur","von","zu","zum","zur","im","in","am","auf","den","dem","ein","eine","einer","einem",
        "nicht","auch","bei","aus","nach","wir","sie","es","sehr","oder","als","hat","sind","werden","ab",
        "wohnung","zimmer","miete","kaufen","mieten","verkauf","verkaufen","haus","schlafzimmer","badezimmer","balkon","aufzug","stock",
        "etage","kaltmiete","warmmiete","nebenkosten","neubau","altbau","küche","kuche","garten","lage","ruhige","helle","renoviert","möbliert","mobliert"
    };

    private static readonly HashSet<string> English = new(StringComparer.Ordinal)
    {
        "the","and","is","with","for","of","to","in","on","at","a","an","this","that","are","from","by","it","has","have","not","or","as",
        "apartment","flat","room","rent","sale","buy","house","bedroom","bedrooms","bathroom","bathrooms","balcony","elevator","floor",
        "furnished","new","modern","spacious","quiet","located","close","near","view","garden","kitchen","available","villa","office","shop"
    };

    // Words Turkish shares with German/English ("salon", "da", "de", "villa", "balkon") are left out on purpose.
    private static readonly HashSet<string> Turkish = new(StringComparer.Ordinal)
    {
        "ve","ile","için","icin","bir","bu","çok","cok","gibi","olan","ama","veya","hem",
        "daire","kiralık","kiralik","satılık","satilik","oda","odalı","odali","mutfak","banyo","asansör","asansor","otopark","bahçe","bahce",
        "eşyalı","esyali","eşyasız","esyasiz","yeni","büyük","buyuk","güzel","guzel","geniş","genis","merkezi","sakin","manzaralı","manzarali",
        "yakın","yakin","mahalle","mahallesi","sokak","cadde","kat","katlı","katli","ev","müstakil","mustakil","dükkan","dukkan","arsa","teras",
        "metrekare","deniz","metro","temiz","bakımlı","bakimli","fırsat","firsat","sahibinden","emlak"
    };

    /// <summary>"ar", "de", "en", "tr", <see cref="Latin"/>, or null when the text cannot be classified.</summary>
    public static string? Detect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        int arabic = 0, latin = 0;
        foreach (var ch in text)
        {
            if (ch is >= '؀' and <= 'ۿ' or >= 'ݐ' and <= 'ݿ' or >= 'ࢠ' and <= 'ࣿ' or >= 'ﭐ' and <= '﷿' or >= 'ﹰ' and <= '﻿')
            {
                if (char.IsLetter(ch)) arabic++;
            }
            else if (ch is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= 'À' and <= 'ɏ')
            {
                if (char.IsLetter(ch)) latin++;
            }
            else if (char.IsLetter(ch))
            {
                return null; // another script (Cyrillic, CJK...): not something this product translates automatically
            }
        }

        var letters = arabic + latin;
        if (letters < 3) return null;

        var arabicShare = (double)arabic / letters;
        if (arabicShare >= 0.5) return "ar";
        if (arabicShare > 0.2) return null; // genuinely mixed
        return DetectLatin(text);
    }

    private static string DetectLatin(string text)
    {
        int deWords = 0, deStrong = 0, deAmbiguous = 0, en = 0, tr = 0, words = 0;
        foreach (var raw in text.Split(
                     [' ', '\t', '\r', '\n', ',', '.', ';', ':', '!', '?', '(', ')', '/', '-', '"', '\'', '’', '·', '|'],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            words++;
            var w = raw.ToLowerInvariant();
            var turkishLower = LowerTurkish(raw);

            if (German.Contains(w)) deWords++;
            if (English.Contains(w)) en++;
            // Upper-case ASCII "I" is "ı" in proper Turkish ("KIRALIK") but often stands for "i" when typed without the dotted capital ("DAIRE").
            if (Turkish.Contains(turkishLower) || Turkish.Contains(w) || Turkish.Contains(w.Replace('ı', 'i'))) tr++;

            if (w.Contains('ß') || w.Contains('ä')) deStrong += 2;
            else if (w.Contains('ö') || w.Contains('ü')) deAmbiguous += 2;

            // Letters no other supported language uses.
            if (raw.IndexOfAny(['ğ', 'Ğ', 'ı', 'ş', 'Ş', 'İ']) >= 0) tr += 2;
            else if (raw.IndexOfAny(['ç', 'Ç']) >= 0) tr += 1;
        }

        // ö/ü are shared by German and Turkish: they only count for German next to real German evidence.
        var de = deWords + deStrong + (deWords + deStrong > 0 ? deAmbiguous : 0);

        if (tr >= 2 && tr >= de + 2 && tr >= en + 2) return "tr";
        if (de >= 2 && de >= en + 2 && de >= tr + 2) return "de";
        if (en >= 2 && en >= de + 2 && en >= tr + 2) return "en";
        if (words >= 1 && de >= 1 && en == 0 && tr == 0) return "de";
        if (words >= 1 && en >= 1 && de == 0 && tr == 0) return "en";
        if (words >= 1 && tr >= 1 && de == 0 && en == 0) return "tr";
        return Latin;
    }

    /// <summary>Which of the supported Latin-script languages a single word is evidence for (read-only helper for the quality inspector; <see cref="Detect"/> does not use it).</summary>
    public readonly record struct WordEvidence(bool German, bool English, bool Turkish)
    {
        public bool Any => German || English || Turkish;

        /// <summary>The one language the word points to, or null when it points to none or to several (e.g. "in").</summary>
        public string? Single => (German ? 1 : 0) + (English ? 1 : 0) + (Turkish ? 1 : 0) == 1 ? (German ? "de" : English ? "en" : "tr") : null;
    }

    public static WordEvidence EvidenceOf(string rawWord)
    {
        if (string.IsNullOrWhiteSpace(rawWord)) return default;
        var w = rawWord.ToLowerInvariant();
        var turkishLower = LowerTurkish(rawWord);
        var de = German.Contains(w) || w.Contains('ß') || w.Contains('ä');
        var en = English.Contains(w);
        var tr = Turkish.Contains(turkishLower) || Turkish.Contains(w) || Turkish.Contains(w.Replace('ı', 'i'))
                 || rawWord.IndexOfAny(['ğ', 'Ğ', 'ı', 'ş', 'Ş', 'İ']) >= 0;
        return new WordEvidence(de, en, tr);
    }

    /// <summary>Turkish lower-casing: I→ı and İ→i (invariant rules would give i and i̇ respectively).</summary>
    private static string LowerTurkish(string value) =>
        value.Replace('I', 'ı').Replace('İ', 'i').ToLowerInvariant();
}
