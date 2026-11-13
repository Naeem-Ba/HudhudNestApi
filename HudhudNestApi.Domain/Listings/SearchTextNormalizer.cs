using System.Text;

namespace HudhudNestApi.Domain.Listings;

/// <summary>
/// The one definition of how listing text and search words are folded before they are compared
/// (QA Phase 7, P7-D05). Arabic is written with optional vowel marks, stretched letters and
/// several interchangeable spellings of the same letter, so a person who types "شقة" must find a
/// listing titled "شقّه", and one who types "اراضي" must find "أراضي". Global listing sites do
/// the same fold (Bayut, Rightmove's location search, ImmoScout's umlaut folding).
///
/// The rules are expressed twice, deliberately side by side: <see cref="Normalize"/> for the
/// query words in C#, and <see cref="ToSqlExpression"/> for the stored generated column
/// <c>Properties.SearchText</c>. SearchTextNormalizerTests asserts that PostgreSQL and C# agree
/// on a sample of spellings, so the two cannot drift apart unnoticed.
///
/// Folding:
///  * Arabic vowel marks (U+064B..U+065F, U+0670) and the stretching letter tatweel (U+0640) are removed.
///  * Alef with hamza or madda, and alef wasla, become a plain alef; alef maqsura becomes yeh;
///    teh marbuta becomes heh; hamza on waw and on yeh become waw and yeh.
///  * Arabic-Indic and Persian digits become ASCII digits.
///  * Turkish letters fold to the Latin letter people type without a Turkish keyboard: ı and İ become i,
///    ş/Ş become s, ç/Ç become c, ğ/Ğ become g (so "Istanbul", "istanbul" and "İstanbul" are one word, and
///    "Igdir" finds "Iğdır"). The capital İ must be folded here rather than lower-cased: lower-casing it is
///    culture-dependent, and the database stores whatever collation it was created with.
///  * Everything is lower-cased (Latin, German umlauts keep their letters; ö and ü are deliberately NOT folded
///    because German and Turkish both use them and a fold would merge "Schön" with "Schon").
/// </summary>
public static class SearchTextNormalizer
{
    /// <summary>PostgreSQL regex (the \uXXXX escapes are interpreted by the regex engine, not by C#).</summary>
    private const string RemovedRegexSql = @"[\u064B-\u065F\u0670\u0640]";

    private static readonly (char From, char To)[] Folds =
    [
        ('أ', 'ا'), ('إ', 'ا'), ('آ', 'ا'), ('ٱ', 'ا'),
        ('ى', 'ي'),
        ('ة', 'ه'),
        ('ؤ', 'و'),
        ('ئ', 'ي'),
        ('٠', '0'), ('١', '1'), ('٢', '2'), ('٣', '3'), ('٤', '4'),
        ('٥', '5'), ('٦', '6'), ('٧', '7'), ('٨', '8'), ('٩', '9'),
        ('۰', '0'), ('۱', '1'), ('۲', '2'), ('۳', '3'), ('۴', '4'),
        ('۵', '5'), ('۶', '6'), ('۷', '7'), ('۸', '8'), ('۹', '9'),
        // Turkish (the migration AddTurkishSearchFold recreates the stored column with these).
        ('ı', 'i'), ('İ', 'i'), ('ş', 's'), ('Ş', 's'), ('ç', 'c'), ('Ç', 'c'), ('ğ', 'g'), ('Ğ', 'g')
    ];

    private static readonly Dictionary<char, char> FoldMap =
        Folds.ToDictionary(pair => pair.From, pair => pair.To);

    /// <summary>Folds one piece of text as the database folds <c>SearchText</c> (minus lower-casing).</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var builder = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (IsRemoved(ch))
                continue;

            builder.Append(FoldMap.TryGetValue(ch, out var folded) ? folded : char.ToLowerInvariant(ch));
        }

        return builder.ToString();
    }

    /// <summary>
    /// Splits a user's search text into the words that must all appear. Separators are any
    /// whitespace and the Arabic/Latin punctuation people type between words; empty fragments
    /// are dropped and the number of words is capped so a pathological query cannot build an
    /// unbounded predicate.
    /// </summary>
    public static IReadOnlyList<string> SplitWords(string? searchTerm, int maxWords = 8)
    {
        var normalized = Normalize(searchTerm);
        if (normalized.Length == 0)
            return Array.Empty<string>();

        return normalized
            .Split(WordSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .Take(maxWords)
            .ToArray();
    }

    /// <summary>
    /// Words that carry no meaning of their own in a listing search ("in", "في", "für"), in the folded form
    /// <see cref="Normalize"/> produces. With "any word may match" they would match half of all listings
    /// (a plain "في" is inside "فيلا"), so they are left out of the query as long as another word remains.
    /// </summary>
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        // Arabic (folded: إلى = الي, على = علي, أو = او)
        "في", "من", "علي", "الي", "عن", "مع", "او", "هذا", "هذه", "ذات", "ذو",
        // English
        "in", "the", "a", "an", "of", "for", "to", "at", "on", "near", "with", "and", "or", "by", "is", "are", "from",
        // German
        "im", "am", "an", "der", "die", "das", "den", "dem", "ein", "eine", "und", "oder", "mit", "für", "bei", "zu", "zum", "zur", "von",
        // Turkish (folded: için = icin)
        "ve", "ile", "bir", "icin", "de", "da", "bu"
    };

    /// <summary>
    /// Words that only say what KIND of place is meant ("شارع بغداد" is the place "بغداد", "Baghdad Street" the
    /// same). Searching for them matches every listing that happens to mention a street, so they are left out
    /// while another word remains.
    /// </summary>
    private static readonly HashSet<string> PlaceDescriptors = new(StringComparer.Ordinal)
    {
        "شارع", "طريق", "حي", "منطقه", "محافظه", "مدينه", "ناحيه",
        "street", "road", "st", "district", "city", "quarter", "neighborhood", "neighbourhood", "governorate", "province",
        "strasse", "straße", "str", "stadt", "viertel", "bezirk", "provinz",
        "cadde", "sokak", "mahalle", "ilce"
    };

    /// <summary>
    /// The words a keyword search looks for, where one match is enough: <see cref="SplitWords"/>, then
    ///  * stop words are dropped (unless nothing else is left, so a query made only of them still searches);
    ///  * words that only name the kind of place (street, district, city...) are dropped the same way;
    ///  * a one-character word is dropped when another word exists (a lone "3" or "ب" is noise next to "شقة");
    ///  * the Arabic article "ال" is removed from the start of a word (when at least three letters remain), so
    ///    "المالكي" also finds "شارع مالكي". The comparison is a substring match, so this only widens it:
    ///    every text that contained "المالكي" still contains "مالكي".
    /// </summary>
    public static IReadOnlyList<string> QueryWords(string? searchTerm, int maxWords = 8)
    {
        var words = SplitWords(searchTerm, maxWords);
        if (words.Count == 0)
            return words;

        var meaningful = words.Where(word => !StopWords.Contains(word)).ToList();
        if (meaningful.Count == 0)
            meaningful = words.ToList();

        var named = meaningful.Where(word => !PlaceDescriptors.Contains(word)).ToList();
        if (named.Count > 0)
            meaningful = named;

        if (meaningful.Count > 1)
            meaningful = meaningful.Where(word => word.Length > 1).DefaultIfEmpty(meaningful[0]).ToList();

        return meaningful
            .Select(word => word.Length >= 5 && word.StartsWith("ال", StringComparison.Ordinal) ? word[2..] : word)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Escapes LIKE metacharacters so a typed % or _ is matched literally (escape character: backslash).</summary>
    public static string EscapeLike(string value)
        => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    /// <summary>
    /// The PostgreSQL expression for the generated column. Built from the same tables as
    /// <see cref="Normalize"/>. Only IMMUTABLE functions (translate, regexp_replace and the ||
    /// operator) so PostgreSQL accepts it in a stored generated column; the case-insensitivity
    /// comes from ILIKE at query time rather than from lower(), whose result depends on the
    /// database collation.
    /// </summary>
    public static string ToSqlExpression(params string[] columns)
    {
        var joined = string.Join(" || ' ' || ", columns.Select(column => $"coalesce({column}, '')"));
        var from = new string(Folds.Select(pair => pair.From).ToArray());
        var to = new string(Folds.Select(pair => pair.To).ToArray());
        return $"translate(regexp_replace({joined}, '{RemovedRegexSql}', '', 'g'), '{from}', '{to}')";
    }

    private static readonly char[] WordSeparators =
        [' ', '\t', '\r', '\n', ',', '،', ';', '؛', '.', '-', '/', '\\', '(', ')', '"', '\'', '«', '»', '!', '؟', '?'];

    private static bool IsRemoved(char ch)
        => (ch >= '\u064B' && ch <= '\u065F') || ch == '\u0670' || ch == '\u0640';
}
