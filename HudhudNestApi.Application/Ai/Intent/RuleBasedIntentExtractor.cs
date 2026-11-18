using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using HudhudNestApi.Application.Locations;
using HudhudNestApi.Domain.Enums;

namespace HudhudNestApi.Application.Ai.Intent;

/// <summary>
/// Understands a property search written in Arabic (Modern Standard or Syrian dialect), German, English or Turkish
/// without any language model: word lists, numbers and their neighbours. Deterministic, instant and free; it never
/// invents a value, so anything it does not recognise is simply left out (and the place words are looked up in the
/// location catalog afterwards, not here). Phase 0 of Hudhud AI; a model-based extractor can replace it later
/// behind <see cref="IIntentExtractor"/>.
/// </summary>
public sealed partial class RuleBasedIntentExtractor : IIntentExtractor
{
    private const int MaxTokens = 60;

    public AiIntent Extract(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return new AiIntent { Kind = AiIntentKind.Unclear };

        var state = new State();
        var prepared = Prepare(message, state);
        var tokens = LocationTextNormalizer.Normalize(prepared)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Take(MaxTokens)
            .ToArray();

        var claimed = new bool[tokens.Length];

        DetectListingType(tokens, claimed, state);
        DetectPropertyType(tokens, claimed, state);
        DetectRooms(tokens, claimed, state);
        DetectArea(tokens, claimed, state);
        DetectFloor(tokens, claimed, state);
        DetectPrices(tokens, claimed, state);
        DetectFeatures(tokens, claimed, state);
        DetectSortAndLanguage(tokens, claimed, state);
        var (candidates, marked) = CollectPlaceCandidates(tokens, claimed);

        var messageLanguage = LocationTextNormalizer.GuessLanguage(message);
        var refinement = tokens.Length > 0 && (AiVocabulary.Refinement.Contains(tokens[0]) || tokens.Length <= 3);

        var intent = new AiIntent
        {
            ListingType = state.ListingType,
            PropertyTypeCode = state.PropertyTypeCode,
            PlaceCandidates = candidates,
            PlaceMarked = marked,
            MinRooms = state.MinRooms,
            MaxRooms = state.MaxRooms,
            MinPrice = state.MinPrice,
            MaxPrice = state.MaxPrice,
            CurrencyCode = state.CurrencyCode,
            CurrencyGuessed = state.CurrencyGuessed,
            MinArea = state.MinArea,
            MaxArea = state.MaxArea,
            FloorFrom = state.FloorFrom,
            FloorTo = state.FloorTo,
            FloorMode = state.FloorMode,
            HasElevator = state.HasElevator,
            HasBalcony = state.HasBalcony,
            HasParkingSpace = state.HasParking,
            Keywords = state.Keywords.Distinct(StringComparer.Ordinal).Take(6).ToList(),
            SortBy = state.SortBy,
            SortDescending = state.SortDescending,
            RequestedLanguage = state.RequestedLanguage,
            MessageLanguage = messageLanguage,
            IsRefinement = refinement
        };

        var kind = Classify(tokens, intent);
        return intent with { Kind = kind };
    }

    /// <summary>
    /// The currency of an amount written without one: under 100,000 it is almost always dollars here, larger
    /// amounts are Syrian pounds. Always shown to the user as a guess (<see cref="AiIntent.CurrencyGuessed"/>).
    /// </summary>
    public static string GuessCurrency(decimal largestAmount) => largestAmount < 100_000m ? "USD" : "SYP";

    private static AiIntentKind Classify(string[] tokens, AiIntent intent)
    {
        var asksValue = tokens.Any(AiVocabulary.ValuationWords.Contains) && tokens.Any(AiVocabulary.Possessive.Contains);
        if (asksValue)
            return AiIntentKind.Valuation;

        if (intent.HasSearchCriteria)
            return AiIntentKind.Search;

        return tokens.Any(AiVocabulary.Help.Contains) || tokens.Length == 0
            ? AiIntentKind.Help
            : AiIntentKind.Unclear;
    }

    // ---------------------------------------------------------------- preparation

    /// <summary>
    /// Digits to ASCII, currency symbols noted, "3+1" (Turkish room count) read, and every number replaced by a
    /// placeholder word so that the normalizer, which treats "." and "," as separators, cannot split "1.5".
    /// </summary>
    private static string Prepare(string message, State state)
    {
        var builder = new StringBuilder(message.Length);
        foreach (var ch in message)
        {
            builder.Append(ch switch
            {
                >= '٠' and <= '٩' => (char)('0' + (ch - '٠')),
                >= '۰' and <= '۹' => (char)('0' + (ch - '۰')),
                '٫' => '.',
                '٬' => ',',
                _ => ch
            });
        }

        var text = builder.ToString();
        if (text.Contains('$')) state.SymbolCurrency = "USD";
        else if (text.Contains('€')) state.SymbolCurrency = "EUR";
        else if (text.Contains("ل.س", StringComparison.Ordinal)) state.SymbolCurrency = "SYP";

        var plus = TurkishRoomsRegex().Match(text);
        if (plus.Success && int.TryParse(plus.Groups[1].Value, CultureInfo.InvariantCulture, out var turkishRooms) && turkishRooms is > 0 and <= 20)
        {
            state.MinRooms = turkishRooms;
            text = text.Remove(plus.Index, plus.Length).Insert(plus.Index, " ");
        }

        // "مليون ونص" / "2 million and a half": the half is added to the number; a bare "مليون" means one million.
        text = HalfMillionRegex().Replace(text, m =>
        {
            var n = m.Groups[1].Success ? ParseNumber(m.Groups[1].Value) ?? 1m : 1m;
            return " " + (n + 0.5m).ToString(CultureInfo.InvariantCulture) + " " + m.Groups[2].Value + " ";
        });
        text = BareMillionRegex().Replace(text, m => " 1 " + m.Groups[1].Value + " ");

        // "40-60 m2", "300–500$": a dash between two numbers is a range.
        text = DashRangeRegex().Replace(text, "$1 to $2");

        return NumberRegex().Replace(text, match =>
        {
            var value = ParseNumber(match.Value);
            if (value is null) return " ";
            state.Numbers.Add(value.Value);
            return $" nx{state.Numbers.Count - 1}x ";
        });
    }

    private static decimal? ParseNumber(string raw)
    {
        // "1.500.000" / "1,500,000": thousands groups. "1.5" / "2,5": a decimal fraction.
        if (ThousandsRegex().IsMatch(raw))
            return decimal.TryParse(raw.Replace(".", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal),
                NumberStyles.None, CultureInfo.InvariantCulture, out var whole) ? whole : null;

        var normalized = raw.Replace(',', '.');
        return decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    private static bool TryNumber(string token, State state, out decimal value)
    {
        value = 0;
        if (token.Length < 4 || !token.StartsWith("nx", StringComparison.Ordinal) || token[^1] != 'x') return false;
        if (!int.TryParse(token.AsSpan(2, token.Length - 3), NumberStyles.None, CultureInfo.InvariantCulture, out var index)) return false;
        if (index < 0 || index >= state.Numbers.Count) return false;
        value = state.Numbers[index];
        return true;
    }

    /// <summary>A small whole number written as digits or as a word ("تلات", "drei", "üç").</summary>
    private static bool TrySmallInteger(string token, State state, out int value)
    {
        value = 0;
        if (TryNumber(token, state, out var number) && number == decimal.Truncate(number) && number is > 0 and <= 300)
        {
            value = (int)number;
            return true;
        }
        if (AiVocabulary.NumberWords.TryGetValue(token, out value)) return true;
        return AiVocabulary.NumberWords.TryGetValue(Unprefixed(token), out value);
    }

    private static bool TryOrdinal(string token, State state, out int value)
    {
        if (AiVocabulary.Ordinals.TryGetValue(token, out value)) return true;
        return TrySmallInteger(token, state, out value) && value <= 200;
    }

    /// <summary>The word without an attached Arabic clitic, when what is left is a known word.</summary>
    private static string Unprefixed(string token)
    {
        foreach (var prefix in AiVocabulary.ArabicPrefixes)
        {
            if (token.Length > prefix.Length + 1 && token.StartsWith(prefix, StringComparison.Ordinal))
            {
                var rest = token[prefix.Length..];
                if (IsKnownWord(rest)) return rest;
            }
        }
        return token;
    }

    private static bool IsKnownWord(string word) =>
        AiVocabulary.Rent.Contains(word) || AiVocabulary.Sale.Contains(word) || AiVocabulary.PropertyTypes.ContainsKey(word) ||
        AiVocabulary.RoomWords.Contains(word) || AiVocabulary.FloorWords.Contains(word) || AiVocabulary.GroundWords.Contains(word) ||
        AiVocabulary.Elevator.Contains(word) || AiVocabulary.Balcony.Contains(word) || AiVocabulary.Parking.Contains(word) ||
        AiVocabulary.Descriptors.ContainsKey(word) || AiVocabulary.NumberWords.ContainsKey(word) || AiVocabulary.Ordinals.ContainsKey(word);

    private static bool Is(HashSet<string> set, string token) => set.Contains(token) || set.Contains(Unprefixed(token));

    private static bool AnyIn(string[] tokens, int from, int to, Func<string, bool> predicate)
    {
        for (var i = Math.Max(0, from); i <= Math.Min(tokens.Length - 1, to); i++)
            if (predicate(tokens[i])) return true;
        return false;
    }

    // ---------------------------------------------------------------- detectors

    private static void DetectListingType(string[] tokens, bool[] claimed, State state)
    {
        bool rent = false, sale = false;
        for (var i = 0; i < tokens.Length; i++)
        {
            if (Is(AiVocabulary.Rent, tokens[i])) { rent = true; claimed[i] = true; }
            else if (Is(AiVocabulary.Sale, tokens[i])) { sale = true; claimed[i] = true; }
        }

        // Both ("for rent or sale") says nothing that narrows the search.
        if (rent != sale)
            state.ListingType = rent ? ListingType.ForRent : ListingType.ForSale;
    }

    private static void DetectPropertyType(string[] tokens, bool[] claimed, State state)
    {
        for (var i = 0; i < tokens.Length; i++)
        {
            var word = Unprefixed(tokens[i]);
            if (!AiVocabulary.PropertyTypes.TryGetValue(word, out var code)) continue;

            claimed[i] = true;
            if (code == "residential-land" && AnyIn(tokens, i - 2, i + 2, AiVocabulary.Agricultural.Contains))
                code = "agricultural-land";
            state.PropertyTypeCode ??= code;
        }

        for (var i = 0; i < tokens.Length; i++)
        {
            if (!AiVocabulary.Detached.Contains(tokens[i])) continue;
            claimed[i] = true;
            state.PropertyTypeCode ??= "house";
        }

        if (state.PropertyTypeCode is "studio")
            state.MinRooms ??= 1;
    }

    private static void DetectRooms(string[] tokens, bool[] claimed, State state)
    {
        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (AiVocabulary.TwoRooms.Contains(token))
            {
                claimed[i] = true;
                state.MinRooms ??= 2;
                continue;
            }

            if (!Is(AiVocabulary.RoomWords, token)) continue;

            // "3 غرف", "drei Zimmer", "3 rooms", "3 oda" (number before), or "غرف 3" (number after).
            if (i > 0 && TrySmallInteger(tokens[i - 1], state, out var before) && before <= 20)
            {
                claimed[i] = claimed[i - 1] = true;
                ApplyRooms(tokens, i - 1, before, state);
            }
            else if (i + 1 < tokens.Length && TrySmallInteger(tokens[i + 1], state, out var after) && after <= 20)
            {
                claimed[i] = claimed[i + 1] = true;
                ApplyRooms(tokens, i, after, state);
            }
        }
    }

    private static void ApplyRooms(string[] tokens, int numberIndex, int rooms, State state)
    {
        if (AnyIn(tokens, numberIndex - 2, numberIndex - 1, t => Is(AiVocabulary.UpTo, t) || Is(AiVocabulary.Below, t)))
            state.MaxRooms = rooms;
        else
            state.MinRooms = rooms;
    }

    private static void DetectArea(string[] tokens, bool[] claimed, State state)
    {
        for (var i = 0; i + 1 < tokens.Length; i++)
        {
            if (!TryNumber(tokens[i], state, out var value) || value <= 0 || value > 1_000_000) continue;
            if (!AiVocabulary.AreaWords.Contains(tokens[i + 1])) continue;

            claimed[i] = claimed[i + 1] = true;
            if (i + 2 < tokens.Length && (tokens[i + 2] is "مربع" or "meters" or "metre"))
                claimed[i + 2] = true;

            // "بين 100 و150 متر", "100 to 150 sqm": the first number of a range carries no unit of its own.
            if (i >= 2 && !claimed[i - 2] && TryNumber(tokens[i - 2], state, out var from) && from > 0 && from < value &&
                tokens[i - 1] is "و" or "ل" or "الي" or "حتي" or "to" or "bis" or "und" or "and" or "ile" or "ve")
            {
                claimed[i - 2] = claimed[i - 1] = true;
                state.MinArea = from;
                state.MaxArea = value;
                continue;
            }

            if (AnyIn(tokens, i - 2, i - 1, t => Is(AiVocabulary.UpTo, t) || Is(AiVocabulary.Below, t)))
                state.MaxArea = value;
            else
                state.MinArea = value;
        }
    }

    private static void DetectFloor(string[] tokens, bool[] claimed, State state)
    {
        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];

            if (Is(AiVocabulary.GroundWords, token))
            {
                claimed[i] = true;
                if (i + 1 < tokens.Length && AiVocabulary.FloorWords.Contains(tokens[i + 1])) claimed[i + 1] = true;
                var negated = AnyIn(tokens, i - 3, i - 1, AiVocabulary.Negations.Contains)
                    || AnyIn(tokens, i + 1, i + 3, t => t is "olmasin" or "degil" or "olmayan" or "istemiyorum");
                if (negated)
                {
                    state.FloorFrom = Math.Max(state.FloorFrom ?? 1, 1);
                }
                else
                {
                    state.FloorFrom = 0;
                    state.FloorTo = 0;
                }
                continue;
            }

            if (Is(AiVocabulary.FloorWords, token))
            {
                if (AnyIn(tokens, i - 2, i - 1, AiVocabulary.Highest.Contains)) { claimed[i] = true; state.FloorMode = FloorMode.Highest; continue; }
                if (AnyIn(tokens, i - 2, i - 1, AiVocabulary.Lowest.Contains)) { claimed[i] = true; state.FloorMode = FloorMode.Lowest; continue; }

                // "طابق 3" / "الطابق الرابع" (after) or "3 stock" / "third floor" / "3rd floor" / "3. kat" (before).
                int floor;
                int numberIndex;
                if (i + 1 < tokens.Length && TryOrdinal(tokens[i + 1], state, out floor)) numberIndex = i + 1;
                else if (i > 0 && TryOrdinal(tokens[i - 1], state, out floor)) numberIndex = i - 1;
                else if (i > 1 && AiVocabulary.OrdinalSuffixes.Contains(tokens[i - 1]) && TryOrdinal(tokens[i - 2], state, out floor))
                {
                    numberIndex = i - 2;
                    claimed[i - 1] = true;
                }
                else continue;

                claimed[i] = claimed[numberIndex] = true;
                ApplyFloor(tokens, Math.Min(i, numberIndex), Math.Max(i, numberIndex), floor, state);
                continue;
            }

            // "مو فوق الرابع": an ordinal right after "فوق"/"تحت" without the word "floor".
            if (AiVocabulary.Ordinals.TryGetValue(token, out var bare) && i > 0
                && (AiVocabulary.Above.Contains(tokens[i - 1]) || AiVocabulary.Below.Contains(tokens[i - 1])))
            {
                claimed[i] = true;
                ApplyFloor(tokens, i, i, bare, state);
            }
        }
    }

    private static void ApplyFloor(string[] tokens, int start, int end, int floor, State state)
    {
        if (floor is < 0 or > 200) return;

        var negated = AnyIn(tokens, start - 4, start - 1, AiVocabulary.Negations.Contains);
        var above = AnyIn(tokens, start - 2, start - 1, AiVocabulary.Above.Contains) || AnyIn(tokens, end + 1, end + 1, t => t is "ustu" or "uzeri");
        var below = AnyIn(tokens, start - 2, start - 1, AiVocabulary.Below.Contains) || AnyIn(tokens, end + 1, end + 1, t => t is "alti" or "altinda");
        var upTo = AnyIn(tokens, start - 2, start - 1, t => Is(AiVocabulary.UpTo, t)) || AnyIn(tokens, end + 1, end + 1, t => t is "kadar");

        if (above && negated) { state.FloorTo = floor; return; }         // "not above the 4th" = at most 4
        if (above) { state.FloorFrom = floor + 1; return; }
        if (below && negated) { state.FloorFrom = floor; return; }
        if (below) { state.FloorTo = Math.Max(floor - 1, 0); return; }
        if (upTo) { state.FloorTo = floor; return; }

        state.FloorFrom = floor;
        state.FloorTo = floor;
    }

    private static void DetectPrices(string[] tokens, bool[] claimed, State state)
    {
        var found = new List<(int Index, decimal Value, string? Currency, bool Strong, decimal Multiplier)>();
        for (var i = 0; i < tokens.Length; i++)
        {
            if (claimed[i] || !TryNumber(tokens[i], state, out var value) || value <= 0) continue;

            var end = i;
            var strong = false;
            var applied = 1m;
            if (end + 1 < tokens.Length && AiVocabulary.Multipliers.TryGetValue(tokens[end + 1], out var multiplier))
            {
                value *= multiplier;
                applied = multiplier;
                end++;
                strong = true;
            }

            string? currency = null;
            if (end + 1 < tokens.Length && TryCurrency(tokens, end + 1, out var code, out var used))
            {
                currency = code;
                end += used;
                strong = true;
            }
            else if (i > 0 && TryCurrency(tokens, i - 1, out var codeBefore, out _))
            {
                currency = codeBefore;
                claimed[i - 1] = true;
                strong = true;
            }

            var qualified = AnyIn(tokens, i - 3, i - 1, t =>
                Is(AiVocabulary.UpTo, t) || Is(AiVocabulary.Below, t) || Is(AiVocabulary.AtLeast, t) || Is(AiVocabulary.Above, t) || Is(AiVocabulary.Between, t));

            if (!strong && !qualified && value < 1_000) continue;

            for (var k = i; k <= end; k++) claimed[k] = true;
            found.Add((i, value, currency, strong, applied));
        }

        if (found.Count == 0) return;

        var currencyCode = found.Select(f => f.Currency).FirstOrDefault(c => c is not null) ?? state.SymbolCurrency;
        var guessed = false;
        if (currencyCode is null)
        {
            // No currency written: a listing price under 100,000 is almost always in dollars here, a larger one in
            // Syrian pounds. Shown to the user as a guess they can correct, never applied silently.
            currencyCode = GuessCurrency(found.Max(f => f.Value));
            guessed = true;
        }

        state.CurrencyCode = currencyCode;
        state.CurrencyGuessed = guessed;

        if (found.Count >= 2)
        {
            var first = found[0];
            var second = found[1];
            var ranged = AnyIn(tokens, first.Index - 3, first.Index - 1, t => Is(AiVocabulary.Between, t) || t is "من" or "von" or "from")
                || AnyIn(tokens, first.Index + 1, second.Index - 1, t => t is "و" or "ل" or "الي" or "حتي" or "to" or "bis" or "und" or "and" or "ile" or "ve");
            if (ranged)
            {
                // "بين 100 و200 ألف" / "zwischen 100 und 200 Tausend": the unit written once applies to both.
                if (first.Multiplier == 1m && second.Multiplier > 1m && first.Value * second.Multiplier <= second.Value)
                    first = first with { Value = first.Value * second.Multiplier };
                state.MinPrice = Math.Min(first.Value, second.Value);
                state.MaxPrice = Math.Max(first.Value, second.Value);
                return;
            }
        }

        var price = found[0];
        var atLeast = AnyIn(tokens, price.Index - 3, price.Index - 1, t => Is(AiVocabulary.AtLeast, t) || Is(AiVocabulary.Above, t));
        var negated = AnyIn(tokens, price.Index - 4, price.Index - 1, AiVocabulary.Negations.Contains);
        if (atLeast && !negated)
            state.MinPrice = price.Value;
        else
            state.MaxPrice = price.Value;     // "تحت", "لحد", "bis", "under" and a bare budget all mean "at most"
    }

    private static bool TryCurrency(string[] tokens, int index, out string code, out int used)
    {
        used = 1;
        var token = Unprefixed(tokens[index]);
        if (AiVocabulary.Currencies.TryGetValue(token, out code!))
        {
            // "ليرة تركية" / "türk lirası" are Turkish lira; plain "ليرة" here means the Syrian pound.
            if (code == "SYP" && index + 1 < tokens.Length && tokens[index + 1] is "تركيه" or "تركي")
            {
                code = "TRY";
                used = 2;
            }
            else if (code == "SYP" && index + 1 < tokens.Length && tokens[index + 1] is "سوريه" or "سوري")
            {
                used = 2;
            }
            return true;
        }

        if (token is "lira" or "liras")
        {
            code = index > 0 && tokens[index - 1] == "turk" ? "TRY" : "SYP";
            return true;
        }
        if (token == "turk" && index + 1 < tokens.Length && tokens[index + 1] is "lirasi" or "lira")
        {
            code = "TRY";
            used = 2;
            return true;
        }

        code = string.Empty;
        return false;
    }

    private static void DetectFeatures(string[] tokens, bool[] claimed, State state)
    {
        for (var i = 0; i < tokens.Length; i++)
        {
            var word = Unprefixed(tokens[i]);
            bool? Value() => AnyIn(tokens, i - 2, i - 1, AiVocabulary.Negations.Contains) ? false : true;

            if (AiVocabulary.Elevator.Contains(word)) { claimed[i] = true; state.HasElevator = Value(); }
            else if (AiVocabulary.Balcony.Contains(word)) { claimed[i] = true; state.HasBalcony = Value(); }
            else if (AiVocabulary.Parking.Contains(word)) { claimed[i] = true; state.HasParking = Value(); }
            else if (AiVocabulary.Descriptors.TryGetValue(word, out var searchWords))
            {
                claimed[i] = true;
                if (!AnyIn(tokens, i - 2, i - 1, AiVocabulary.Negations.Contains))
                    state.Keywords.AddRange(searchWords);
            }
        }

        // "without elevator" says the user does not need one, not that they refuse one: no filter.
        if (state.HasElevator == false) state.HasElevator = null;
        if (state.HasBalcony == false) state.HasBalcony = null;
        if (state.HasParking == false) state.HasParking = null;
    }

    private static void DetectSortAndLanguage(string[] tokens, bool[] claimed, State state)
    {
        for (var i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i];
            if (AiVocabulary.LanguageRequests.TryGetValue(token, out var language))
            {
                claimed[i] = true;
                state.RequestedLanguage = language;
            }
            else if (AiVocabulary.Cheapest.Contains(token)) { claimed[i] = true; state.SortBy = "Price"; state.SortDescending = false; }
            else if (AiVocabulary.Expensive.Contains(token)) { claimed[i] = true; state.SortBy = "Price"; state.SortDescending = true; }
            else if (AiVocabulary.Largest.Contains(token)) { claimed[i] = true; state.SortBy = "Area"; state.SortDescending = true; }
            else if (AiVocabulary.Newest.Contains(token)) { claimed[i] = true; state.SortBy = "CreatedAt"; state.SortDescending = true; }
        }
    }

    /// <summary>
    /// Words nobody claimed, in the order they may name a place: words after a place marker first, then any other
    /// word of three letters or more that is not a stop word. Prefixed forms ("بالمزة") are offered without the
    /// clitic too. The location catalog decides later whether any of them really is a place.
    /// </summary>
    private static (IReadOnlyList<string> Candidates, bool Marked) CollectPlaceCandidates(string[] tokens, bool[] claimed)
    {
        var marked = new List<string>();
        var loose = new List<string>();

        for (var i = 0; i < tokens.Length; i++)
        {
            if (claimed[i] || tokens[i].StartsWith("nx", StringComparison.Ordinal)) continue;

            var afterMarker = i > 0 && AiVocabulary.PlaceMarkers.Contains(tokens[i - 1]);
            if (IsNoise(tokens[i]))
                continue;

            var variants = new List<string> { tokens[i] };
            foreach (var prefix in AiVocabulary.ArabicPrefixes)
            {
                if (tokens[i].Length >= prefix.Length + 3 && tokens[i].StartsWith(prefix, StringComparison.Ordinal))
                {
                    variants.Insert(0, tokens[i][prefix.Length..]);
                    break;
                }
            }

            // Two-word names ("باب توما", "Bab Touma") are tried as a pair before the single word.
            if (i + 1 < tokens.Length && !claimed[i + 1] && (!IsNoise(tokens[i + 1]) || AiVocabulary.PlaceAdjectives.Contains(tokens[i + 1])) && !tokens[i + 1].StartsWith("nx", StringComparison.Ordinal))
                variants.Insert(0, variants[0] + " " + tokens[i + 1]);

            var marker = afterMarker || (variants.Count > 1 && tokens[i].StartsWith("ب", StringComparison.Ordinal) && tokens[i].Length >= 4);
            foreach (var v in variants.Where(v => v.Replace(" ", "", StringComparison.Ordinal).Length >= 3))
            {
                var target = marker ? marked : loose;
                if (!target.Contains(v, StringComparer.Ordinal)) target.Add(v);
            }
        }

        var all = marked.Concat(loose).Distinct(StringComparer.Ordinal).Take(6).ToList();
        return (all, marked.Count > 0);
    }

    /// <summary>Words that are never part of a place name: markers, stop words, qualifiers and conversation words.</summary>
    private static bool IsNoise(string token)
        => AiVocabulary.PlaceMarkers.Contains(token) || AiVocabulary.StopWords.Contains(token) ||
           AiVocabulary.Negations.Contains(token) || AiVocabulary.Refinement.Contains(token) ||
           AiVocabulary.Help.Contains(token) || AiVocabulary.UpTo.Contains(token) || AiVocabulary.AtLeast.Contains(token) ||
           AiVocabulary.Above.Contains(token) || AiVocabulary.Below.Contains(token) || AiVocabulary.Between.Contains(token) ||
           AiVocabulary.ValuationWords.Contains(token) || AiVocabulary.Possessive.Contains(token) ||
           AiVocabulary.LanguageRequests.ContainsKey(token);

    [GeneratedRegex(@"(?:(\d+(?:[.,]\d+)?)\s*)?(مليون|million|milyon|mio)\s*(?:و\s*نصف?|and a half|buçuk|einhalb)(?!\S)", RegexOptions.IgnoreCase)]
    private static partial Regex HalfMillionRegex();

    [GeneratedRegex(@"(?<![\d.,]\s*)(?<!\S)(?:بـ?|ب\s)?(مليون)(?!\S)")]
    private static partial Regex BareMillionRegex();

    [GeneratedRegex(@"(?<![\d.,])(\d+(?:[.,]\d+)?)\s*[-–]\s*(\d+(?:[.,]\d+)?)(?![\d.,])")]
    private static partial Regex DashRangeRegex();

    [GeneratedRegex(@"(?<!\d)(\d{1,2})\s*\+\s*1(?!\d)")]
    private static partial Regex TurkishRoomsRegex();

    [GeneratedRegex(@"\d{1,3}(?:[.,]\d{3})+(?![\d.,])|\d+(?:[.,]\d+)?")]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"^\d{1,3}(?:[.,]\d{3})+$")]
    private static partial Regex ThousandsRegex();

    private sealed class State
    {
        public List<decimal> Numbers { get; } = new();
        public string? SymbolCurrency { get; set; }
        public ListingType? ListingType { get; set; }
        public string? PropertyTypeCode { get; set; }
        public int? MinRooms { get; set; }
        public int? MaxRooms { get; set; }
        public decimal? MinPrice { get; set; }
        public decimal? MaxPrice { get; set; }
        public string? CurrencyCode { get; set; }
        public bool CurrencyGuessed { get; set; }
        public decimal? MinArea { get; set; }
        public decimal? MaxArea { get; set; }
        public int? FloorFrom { get; set; }
        public int? FloorTo { get; set; }
        public FloorMode? FloorMode { get; set; }
        public bool? HasElevator { get; set; }
        public bool? HasBalcony { get; set; }
        public bool? HasParking { get; set; }
        public List<string> Keywords { get; } = new();
        public string? SortBy { get; set; }
        public bool? SortDescending { get; set; }
        public string? RequestedLanguage { get; set; }
    }
}
