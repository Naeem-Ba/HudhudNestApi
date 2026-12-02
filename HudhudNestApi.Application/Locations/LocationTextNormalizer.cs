using System.Globalization;
using System.Text;

namespace HudhudNestApi.Application.Locations;

/// <summary>
/// One comparison form for place names in Arabic, English, German and Turkish, so that "المزة", "مزّة", "Al-Mazzeh"
/// and "mazzeh" can be matched without trusting exact spelling. The result is only for matching and
/// indexing; it is never shown to a user and never replaces the official name.
/// </summary>
public static class LocationTextNormalizer
{
    /// <summary>Words that describe the kind of area, not its name ("محافظة دمشق" is "دمشق").</summary>
    private static readonly HashSet<string> AdministrativeWords = new(StringComparer.Ordinal)
    {
        "محافظه", "محافظة", "منطقه", "منطقة", "مدينه", "مدينة", "حي", "شارع", "ناحيه", "قضاء",
        "governorate", "province", "district", "city", "neighbourhood", "neighborhood", "quarter", "street", "road",
        "gouvernement", "bezirk", "stadt", "viertel", "strasse", "str"
    };

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        var decomposed = value.Trim().Normalize(NormalizationForm.FormKD);
        var builder = new StringBuilder(decomposed.Length);

        foreach (var ch in decomposed)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(ch);
            // Combining marks cover Arabic harakat and Latin accents alike.
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.SpacingCombiningMark)
                continue;
            if (ch == 'ـ' || ch == '‌' || ch == '‍') continue; // tatweel, zero-width joiners

            builder.Append(MapChar(ch));
        }

        var folded = builder.ToString().ToLowerInvariant()
            .Replace("ß", "ss", StringComparison.Ordinal);

        // Letters and digits stay; everything else is a separator.
        var tokens = new List<string>();
        var current = new StringBuilder();
        foreach (var ch in folded)
        {
            if (char.IsLetterOrDigit(ch)) current.Append(ch);
            else if (current.Length > 0) { tokens.Add(current.ToString()); current.Clear(); }
        }
        if (current.Length > 0) tokens.Add(current.ToString());

        var result = new List<string>(tokens.Count);
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = StripDefiniteArticle(tokens[i], hasNext: i < tokens.Count - 1);
            if (token.Length > 0) result.Add(token);
        }

        return string.Join(' ', result);
    }

    /// <summary>
    /// <see cref="Normalize"/> without the descriptive words; used to compare a provider's "Damascus Governorate"
    /// with our "دمشق". Falls back to the full form when nothing else is left.
    /// </summary>
    public static string NormalizeCore(string? value)
    {
        var normalized = Normalize(value);
        if (normalized.Length == 0) return normalized;

        var core = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(t => !AdministrativeWords.Contains(t))
            .ToArray();
        return core.Length == 0 ? normalized : string.Join(' ', core);
    }

    /// <summary>All names of a place folded into one searchable string (distinct parts, space separated).</summary>
    public static string BuildSearchText(params string?[] names)
    {
        var parts = new List<string>();
        foreach (var name in names)
        {
            var normalized = Normalize(name);
            if (normalized.Length > 0 && !parts.Contains(normalized, StringComparer.Ordinal))
                parts.Add(normalized);
        }
        return string.Join(' ', parts);
    }

    /// <summary>1 for identical normalized names, falling towards 0 as they differ (Levenshtein ratio).</summary>
    public static double Similarity(string? a, string? b)
    {
        var x = NormalizeCore(a);
        var y = NormalizeCore(b);
        if (x.Length == 0 || y.Length == 0) return 0;
        if (string.Equals(x, y, StringComparison.Ordinal)) return 1;

        var distance = Levenshtein(x, y);
        return 1.0 - (double)distance / Math.Max(x.Length, y.Length);
    }

    /// <summary>"ar", "en", "de", "tr" or null from the script of the text (mixed or undecidable text gives null).</summary>
    /// <summary>True when the text contains any Arabic letter: such a text cannot be an English, German or Turkish name.</summary>
    public static bool HasArabicLetters(string? value) =>
        !string.IsNullOrEmpty(value) && value.Any(c => c is >= '\u0600' and <= '\u06FF' or >= '\u0750' and <= '\u077F');

    public static string? GuessLanguage(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var arabic = value.Count(c => c is >= '؀' and <= 'ۿ' or >= 'ݐ' and <= 'ݿ');
        var latin = value.Count(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or 'ä' or 'ö' or 'ü' or 'ß' or 'Ä' or 'Ö' or 'Ü' or 'ç' or 'Ç' or 'ğ' or 'Ğ' or 'ı' or 'İ' or 'ş' or 'Ş');
        if (arabic > 0 && latin == 0) return "ar";
        if (latin > 0 && arabic == 0)
        {
            // ğ, ı, ş and İ exist in no other supported language; ö/ü alone stay German (they are shared).
            if (value.Any(c => c is 'ğ' or 'Ğ' or 'ı' or 'İ' or 'ş' or 'Ş')) return "tr";
            return value.Any(c => c is 'ä' or 'ö' or 'ü' or 'ß' or 'Ä' or 'Ö' or 'Ü') ? "de" : "en";
        }
        return null;
    }

    public static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    private static char MapChar(char ch) => ch switch
    {
        'أ' or 'إ' or 'آ' or 'ٱ' => 'ا',
        'ى' or 'ئ' => 'ي',
        'ة' => 'ه',
        'ؤ' => 'و',
        'ı' => 'i', // Turkish dotless i: "Iğdır" typed as "Igdir" is the same place (İ, ş, ç, ğ already decompose to plain letters)
        'ک' => 'ك',
        'ی' => 'ي',
        // Arabic-Indic and Eastern Arabic-Indic digits.
        >= '٠' and <= '٩' => (char)('0' + (ch - '٠')),
        >= '۰' and <= '۹' => (char)('0' + (ch - '۰')),
        _ => ch
    };

    // "al"/"el" as a separate token, or the Arabic ال prefix, carry no information for matching.
    private static string StripDefiniteArticle(string token, bool hasNext)
    {
        if (hasNext && (token is "al" or "el" or "ال")) return string.Empty;
        if (token.Length > 3 && token.StartsWith("ال", StringComparison.Ordinal)) return token[2..];
        return token;
    }

    private static int Levenshtein(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) previous[j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }
            (previous, current) = (current, previous);
        }
        return previous[b.Length];
    }
}
