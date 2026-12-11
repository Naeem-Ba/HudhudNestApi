using System.Text.Json;

namespace HudhudNestApi.Application.Listings.Translations.Quality;

/// <summary>What the guardian would decide for one field. The numeric values are what is stored in <c>ListingTranslations.QualityStatus</c>.</summary>
public enum FieldQuality
{
    /// <summary>Everything is in the target language or protected (numbers, links, known names).</summary>
    Clean = 1,

    /// <summary>Only likely proper names remain in another language: they are not translated, shown as they are and queued for review.</summary>
    Partial = 2,

    /// <summary>Segments the guardian cannot classify with confidence: not assumed correct because they are short.</summary>
    NeedsReview = 3,

    /// <summary>A foreign word or phrase is left that no approved source resolves.</summary>
    Failed = 4
}

public enum SegmentClass
{
    InTarget = 0,
    Protected = 1,
    LikelyName = 2,
    UnresolvedForeign = 3,
    Uncertain = 4
}

/// <summary>One finding in a text, by position only: the text itself is never copied into details or metrics.</summary>
public sealed record SegmentFinding(
    int Start, int Length, SegmentClass Class, string Script, string? Language, double Confidence, int Words, string? Cue);

public sealed record QualityReport(
    FieldQuality Quality, string Problem, string Target, IReadOnlyList<SegmentFinding> Findings, int Segments)
{
    /// <summary>True when the enforcing policy (not active in S1) would replace the field by a translated notice.</summary>
    public bool WouldFallback => Quality is FieldQuality.Failed or FieldQuality.NeedsReview;

    public static string ProblemName(FieldQuality q, IReadOnlyList<SegmentFinding> f) => q switch
    {
        FieldQuality.Clean => "none",
        FieldQuality.Partial => "likely_name",
        FieldQuality.NeedsReview => "uncertain",
        _ => f.Any(x => x.Class == SegmentClass.UnresolvedForeign && x.Script == "other") ? "other_script" : "foreign_text"
    };

    private static string Name(SegmentClass c) => c switch
    {
        SegmentClass.Protected => "protected",
        SegmentClass.LikelyName => "name",
        SegmentClass.UnresolvedForeign => "foreign",
        SegmentClass.Uncertain => "uncertain",
        _ => "target"
    };

    /// <summary>Compact JSON for <c>QualityDetails</c>: positions, classes, languages and confidence. No text.</summary>
    public string ToDetailsJson(int qualityVersion, string shown)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteNumber("v", qualityVersion);
            w.WriteString("shown", shown);
            w.WriteString("target", Target);
            w.WriteString("problem", Problem);
            w.WriteNumber("segments", Segments);
            w.WriteStartArray("findings");
            foreach (var f in Findings.Where(x => x.Class != SegmentClass.InTarget).Take(40))
            {
                w.WriteStartObject();
                w.WriteNumber("s", f.Start);
                w.WriteNumber("l", f.Length);
                w.WriteString("c", Name(f.Class));
                w.WriteString("script", f.Script);
                if (f.Language is not null) w.WriteString("lang", f.Language);
                w.WriteNumber("conf", Math.Round(f.Confidence, 2));
                w.WriteNumber("w", f.Words);
                if (f.Cue is not null) w.WriteString("cue", f.Cue);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }
}
