using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using HudhudNestApi.Application.Ai.Intent;
using HudhudNestApi.Application.Locations;
using HudhudNestApi.Domain.Enums;

namespace HudhudNestApi.Application.Tests.Ai.Eval;

/// <summary>One case of eval-cases.json: a message, the UI language and the fields the message states.</summary>
public sealed record AiEvalCase(string Id, string Group, string Text, string Ui, Dictionary<string, JsonElement> Expected);

public sealed record AiEvalCaseFile(int Version, string Description, IReadOnlyList<AiEvalCase> Cases);

/// <summary>Outcome of one field of one case.</summary>
public sealed record AiEvalFieldResult(string Field, string? Expected, string? Actual, bool Correct);

public sealed record AiEvalCaseResult(AiEvalCase Case, IReadOnlyList<AiEvalFieldResult> Fields, IReadOnlyList<string> Invented)
{
    public bool AllCorrect => Fields.All(f => f.Correct) && Invented.Count == 0;
}

/// <summary>
/// Scores an <see cref="AiIntent"/> against a case (doc 18, part A). Every expected field must match; a field the
/// message does not state but the extractor filled counts as invented. A guessed currency is not invented (it is
/// shown to the user as a guess), and keywords are not scored.
/// </summary>
public static class AiEvalScorer
{
    public static readonly string[] Fields =
    [
        "kind", "listingType", "propertyType", "place", "minRooms", "maxRooms", "minPrice", "maxPrice", "currency",
        "minArea", "maxArea", "floorFrom", "floorTo", "floorMode", "elevator", "balcony", "parking", "sort", "answerLanguage"
    ];

    public static AiEvalCaseFile Load(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<AiEvalCaseFile>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web))
               ?? throw new InvalidOperationException("Empty case file.");
    }

    public static AiEvalCaseResult Score(AiEvalCase evalCase, AiIntent intent)
    {
        var actual = Describe(intent);
        var results = new List<AiEvalFieldResult>();
        var invented = new List<string>();

        // A greeting, a valuation question or an unclear message never runs a search, so only its kind is scored.
        var expectsSearch = !evalCase.Expected.TryGetValue("kind", out var kindElement) || kindElement.GetString() == "search";

        foreach (var field in Fields)
        {
            if (!expectsSearch && field != "kind") continue;

            evalCase.Expected.TryGetValue(field, out var expectedElement);
            var expected = field == "kind" && expectedElement.ValueKind == JsonValueKind.Undefined
                ? "search"
                : ValueOf(expectedElement);
            actual.TryGetValue(field, out var got);

            if (expected is not null)
            {
                results.Add(new AiEvalFieldResult(field, expected, got, Matches(field, expected, got, intent)));
            }
            else if (got is not null && !(field == "currency" && intent.CurrencyGuessed) && !(field == "place" && !intent.PlaceMarked))
            {
                invented.Add(field);
            }
        }

        return new AiEvalCaseResult(evalCase, results, invented);
    }

    private static bool Matches(string field, string expected, string? got, AiIntent intent)
    {
        if (field == "place")
        {
            var wanted = LocationTextNormalizer.NormalizeCore(expected);
            return intent.PlaceCandidates.Take(2).Any(c => LocationTextNormalizer.NormalizeCore(c) == wanted);
        }

        if (field == "currency" && intent.CurrencyGuessed) return false;
        return string.Equals(expected, got, StringComparison.Ordinal);
    }

    private static string? ValueOf(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.GetDecimal().ToString(CultureInfo.InvariantCulture),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null
    };

    public static Dictionary<string, string?> Describe(AiIntent intent) => new()
    {
        ["kind"] = intent.Kind switch
        {
            AiIntentKind.Search => "search",
            AiIntentKind.Help => "help",
            AiIntentKind.Valuation => "valuation",
            _ => "unclear"
        },
        ["listingType"] = intent.ListingType switch { ListingType.ForRent => "rent", ListingType.ForSale => "sale", _ => null },
        ["propertyType"] = intent.PropertyTypeCode,
        ["place"] = intent.PlaceCandidates.Count > 0 ? intent.PlaceCandidates[0] : null,
        ["minRooms"] = Num(intent.MinRooms),
        ["maxRooms"] = Num(intent.MaxRooms),
        ["minPrice"] = Num(intent.MinPrice),
        ["maxPrice"] = Num(intent.MaxPrice),
        ["currency"] = intent.CurrencyCode,
        ["minArea"] = Num(intent.MinArea),
        ["maxArea"] = Num(intent.MaxArea),
        ["floorFrom"] = Num(intent.FloorFrom),
        ["floorTo"] = Num(intent.FloorTo),
        ["floorMode"] = intent.FloorMode switch { FloorMode.Highest => "highest", FloorMode.Lowest => "lowest", _ => null },
        ["elevator"] = Bool(intent.HasElevator),
        ["balcony"] = Bool(intent.HasBalcony),
        ["parking"] = Bool(intent.HasParkingSpace),
        ["sort"] = (intent.SortBy, intent.SortDescending) switch
        {
            ("Price", false) => "cheapest",
            ("Price", true) => "most-expensive",
            ("Area", true) => "largest",
            ("CreatedAt", true) => "newest",
            (null, _) => null,
            var other => $"{other.SortBy}:{other.SortDescending}"
        },
        ["answerLanguage"] = intent.RequestedLanguage
    };

    private static string? Num(int? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static string? Num(decimal? value) => value is { } v ? decimal.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture) : null;

    private static string? Bool(bool? value) => value is null ? null : value.Value ? "true" : "false";

    /// <summary>Summary numbers in the shape of doc 18's acceptance table.</summary>
    public sealed record Summary(
        int Cases,
        int FullyCorrect,
        int FieldsChecked,
        int FieldsCorrect,
        int Invented,
        IReadOnlyDictionary<string, (int Checked, int Correct)> ByGroup,
        IReadOnlyDictionary<string, (int Checked, int Correct)> ByField)
    {
        public double FieldAccuracy => FieldsChecked == 0 ? 0 : (double)FieldsCorrect / FieldsChecked;
    }

    public static Summary Summarize(IReadOnlyList<AiEvalCaseResult> results)
    {
        var byGroup = results.GroupBy(r => r.Case.Group).ToDictionary(
            g => g.Key,
            g => (g.Sum(r => r.Fields.Count), g.Sum(r => r.Fields.Count(f => f.Correct))));
        var byField = results.SelectMany(r => r.Fields).GroupBy(f => f.Field).ToDictionary(
            g => g.Key,
            g => (g.Count(), g.Count(f => f.Correct)));

        return new Summary(
            results.Count,
            results.Count(r => r.AllCorrect),
            results.Sum(r => r.Fields.Count),
            results.Sum(r => r.Fields.Count(f => f.Correct)),
            results.Sum(r => r.Invented.Count),
            byGroup,
            byField);
    }

    public static string Report(string title, IReadOnlyList<AiEvalCaseResult> results, Summary summary)
    {
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"# {title}");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Cases: {summary.Cases}; fully correct: {summary.FullyCorrect} ({Pct(summary.FullyCorrect, summary.Cases)})");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Field accuracy: {summary.FieldsCorrect}/{summary.FieldsChecked} ({Pct(summary.FieldsCorrect, summary.FieldsChecked)})");
        sb.AppendLine(CultureInfo.InvariantCulture, $"- Invented fields (filled although not in the message): {summary.Invented}");
        sb.AppendLine();
        sb.AppendLine("| Group | Fields correct |");
        sb.AppendLine("|---|---|");
        foreach (var (group, (all, correct)) in summary.ByGroup.OrderBy(g => g.Key, StringComparer.Ordinal))
            sb.AppendLine(CultureInfo.InvariantCulture, $"| {group} | {correct}/{all} ({Pct(correct, all)}) |");
        sb.AppendLine();
        sb.AppendLine("| Field | Correct |");
        sb.AppendLine("|---|---|");
        foreach (var field in Fields.Where(summary.ByField.ContainsKey))
        {
            var (all, correct) = summary.ByField[field];
            sb.AppendLine(CultureInfo.InvariantCulture, $"| {field} | {correct}/{all} ({Pct(correct, all)}) |");
        }

        sb.AppendLine();
        sb.AppendLine("## Cases with a wrong or invented field");
        sb.AppendLine();
        foreach (var result in results.Where(r => !r.AllCorrect))
        {
            var wrong = result.Fields.Where(f => !f.Correct).Select(f => $"{f.Field}: expected {f.Expected}, got {f.Actual ?? "—"}");
            var invented = result.Invented.Select(f => $"{f} invented");
            sb.AppendLine(CultureInfo.InvariantCulture, $"- `{result.Case.Id}` {result.Case.Text} → {string.Join("; ", wrong.Concat(invented))}");
        }

        return sb.ToString();
    }

    private static string Pct(int part, int all) => all == 0 ? "—" : (100.0 * part / all).ToString("0.0", CultureInfo.InvariantCulture) + "%";
}
