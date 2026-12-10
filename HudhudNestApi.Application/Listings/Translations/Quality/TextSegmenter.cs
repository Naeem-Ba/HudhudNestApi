using System.Text.RegularExpressions;

namespace HudhudNestApi.Application.Listings.Translations.Quality;

public enum WordScript { Arabic, Latin, Other }

/// <summary>A word: its position in the original text, script and shape. Positions index the original string, which is never modified.</summary>
public sealed record WordToken(int Start, int Length, WordScript Script, string Text, bool TitleCase, bool AllCaps, bool ClauseStart, bool BreakBefore);

/// <summary>A span that is never judged: number, link, e-mail address or phone number.</summary>
public sealed record ProtectedSpan(int Start, int Length);

/// <summary>
/// Splits a text into words (with position, script and shape) and protected spans, without changing it. Pure, allocation-light and
/// deterministic. Sentence punctuation and any other non-letter character is a break: a run of words never spans a break, which is
/// what keeps "Sea View, Balkon" two groups and a list of amenities from being read as one foreign phrase.
/// </summary>
public static class TextSegmenter
{
    private static readonly Regex Protected = new(
        @"(https?://\S+|www\.\S+)|([\w.+\-]+@[\w\-]+(\.[\w\-]+)+)|(\+?\d[\d\s().,/\-]*\d|\d)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    public static (IReadOnlyList<WordToken> Words, IReadOnlyList<ProtectedSpan> Protected) Split(string text)
    {
        var protectedSpans = new List<ProtectedSpan>();
        var mask = new bool[text.Length];
        try
        {
            foreach (Match m in Protected.Matches(text))
            {
                protectedSpans.Add(new ProtectedSpan(m.Index, m.Length));
                for (var i = m.Index; i < m.Index + m.Length; i++) mask[i] = true;
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // Pathological input: judge the letters only, never fail a read because of the inspector.
        }

        var words = new List<WordToken>();
        var i0 = 0;
        var breakBefore = true;
        var clauseStart = true;
        while (i0 < text.Length)
        {
            var ch = text[i0];
            if (mask[i0])
            {
                // A protected span does not break a run of words ("Apartment 3 rooms").
                i0++;
                continue;
            }
            if (char.IsLetter(ch))
            {
                var start = i0;
                var arabic = 0;
                var latin = 0;
                var other = 0;
                var startScript = ScriptOf(ch);
                // A word never mixes scripts: an Arabic prefix glued to a Latin word ("وWC") is two words.
                while (i0 < text.Length && !mask[i0]
                       && ((char.IsLetter(text[i0]) && ScriptOf(text[i0]) == startScript) || IsMark(text[i0]) || IsInnerJoiner(text, i0)))
                {
                    var c = text[i0];
                    if (char.IsLetter(c))
                    {
                        if (IsArabic(c)) arabic++;
                        else if (IsLatin(c)) latin++;
                        else other++;
                    }
                    i0++;
                }
                var raw = text.Substring(start, i0 - start);
                var script = arabic >= latin && arabic >= other && arabic > 0 ? WordScript.Arabic
                    : latin >= other && latin > 0 ? WordScript.Latin
                    : WordScript.Other;
                var letters = arabic + latin + other;
                words.Add(new WordToken(
                    start, i0 - start, script, raw,
                    TitleCase: script == WordScript.Latin && char.IsUpper(raw[0]) && raw.Skip(1).All(c => !char.IsUpper(c)),
                    AllCaps: script == WordScript.Latin && letters >= 2 && raw.Where(char.IsLetter).All(char.IsUpper),
                    ClauseStart: clauseStart,
                    BreakBefore: breakBefore));
                breakBefore = false;
                clauseStart = false;
                continue;
            }

            if (!char.IsWhiteSpace(ch) && !char.IsDigit(ch))
            {
                breakBefore = true;
                if (ch is '.' or '!' or '?' or '؟' or ';' or '\n' or '\r' or '…') clauseStart = true;
            }
            else if (ch is '\n' or '\r')
            {
                breakBefore = true;
                clauseStart = true;
            }
            i0++;
        }

        return (words, protectedSpans);
    }

    private static WordScript ScriptOf(char c) => IsArabic(c) ? WordScript.Arabic : IsLatin(c) ? WordScript.Latin : WordScript.Other;

    private static bool IsMark(char c) => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark or System.Globalization.UnicodeCategory.EnclosingMark;

    // An apostrophe or hyphen between two letters belongs to the word ("don't", "Wi-Fi", "Al-Mazzeh").
    private static bool IsInnerJoiner(string text, int i)
        => text[i] is '\'' or '’' or '-' && i > 0 && i + 1 < text.Length && char.IsLetter(text[i - 1]) && char.IsLetter(text[i + 1]);

    public static bool IsArabic(char ch) =>
        ch is >= '؀' and <= 'ۿ' or >= 'ݐ' and <= 'ݿ' or >= 'ࢠ' and <= 'ࣿ' or >= 'ﭐ' and <= '﷿' or >= 'ﹰ' and <= '﻿';

    public static bool IsLatin(char ch) => ch is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= 'À' and <= 'ɏ';
}
