using System.Text;
using HudhudNestApi.Application.Listings.Translations.Quality;
using Xunit;

namespace HudhudNestApi.Application.Tests.Listings.Quality;

/// <summary>Measures the guardian's classification against the hand-labelled synthetic corpus (see <see cref="QualityCorpus"/>).</summary>
[Trait("Feature", "TranslationQuality")]
public sealed class TranslationQualityCorpusTests
{
    private static Expected Decide(QualityReport r) => r.Quality switch
    {
        FieldQuality.Clean => Expected.Clean,
        FieldQuality.Partial => Expected.Partial,
        _ => Expected.Fallback
    };

    [Fact(DisplayName = "Corpus: accuracy per category, confusion matrix and the pinned floors")]
    public void Corpus_Accuracy()
    {
        var inspector = new TranslationQualityInspector();
        var rows = QualityCorpus.All.Select(s => (Sample: s, Report: inspector.Inspect(s.Text, s.Target))).ToList();

        var sb = new StringBuilder();
        sb.AppendLine($"samples: {rows.Count}");
        sb.AppendLine("| category | n | correct | clean | partial | needs_review | failed |");
        sb.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var g in rows.GroupBy(r => r.Sample.Category).OrderBy(g => g.Key))
            sb.AppendLine($"| {g.Key} | {g.Count()} | {g.Count(r => Decide(r.Report) == r.Sample.Expected)} | " +
                          $"{g.Count(r => r.Report.Quality == FieldQuality.Clean)} | {g.Count(r => r.Report.Quality == FieldQuality.Partial)} | " +
                          $"{g.Count(r => r.Report.Quality == FieldQuality.NeedsReview)} | {g.Count(r => r.Report.Quality == FieldQuality.Failed)} |");

        sb.AppendLine();
        sb.AppendLine("confusion (rows = labelled, columns = decided)");
        sb.AppendLine("| labelled \\ decided | Clean | Partial | Fallback |");
        sb.AppendLine("|---|---|---|---|");
        foreach (var e in Enum.GetValues<Expected>())
            sb.AppendLine($"| {e} | {rows.Count(r => r.Sample.Expected == e && Decide(r.Report) == Expected.Clean)} | " +
                          $"{rows.Count(r => r.Sample.Expected == e && Decide(r.Report) == Expected.Partial)} | " +
                          $"{rows.Count(r => r.Sample.Expected == e && Decide(r.Report) == Expected.Fallback)} |");

        sb.AppendLine();
        sb.AppendLine("misclassified:");
        foreach (var r in rows.Where(r => Decide(r.Report) != r.Sample.Expected))
            sb.AppendLine($"- [{r.Sample.Category}/{r.Sample.Target}] expected {r.Sample.Expected}, got {r.Report.Quality}: {r.Sample.Text}");

        var path = Environment.GetEnvironmentVariable("TQ_CORPUS_REPORT");
        if (!string.IsNullOrEmpty(path)) File.WriteAllText(path, sb.ToString());

        // Floors: pure same-language text must never be treated as a problem (too strict a policy would hide good content);
        // whole-other-language text must always be caught.
        var pure = rows.Where(r => r.Sample.Category.StartsWith("A ")).ToList();
        Assert.True(pure.Count(r => r.Report.WouldFallback) == 0,
            "false fallbacks on pure text:\n" + string.Join("\n", pure.Where(r => r.Report.WouldFallback).Select(r => r.Sample.Text)));
        Assert.All(rows.Where(r => r.Sample.Category.StartsWith("B ")), r => Assert.True(r.Report.WouldFallback, r.Sample.Text));
        // Names written in the text's own script must not be flagged, and names after a cue are kept as names (reviewed, not failed).
        Assert.All(rows.Where(r => r.Sample.Category.StartsWith("H ")), r => Assert.False(r.Report.WouldFallback, r.Sample.Text));
        Assert.All(rows.Where(r => r.Sample.Category.StartsWith("D ")), r => Assert.Equal(FieldQuality.Partial, r.Report.Quality));
        // Category G (same-script foreign words missing from the lists) is a KNOWN recall gap: it is reported, never asserted.
    }
}
