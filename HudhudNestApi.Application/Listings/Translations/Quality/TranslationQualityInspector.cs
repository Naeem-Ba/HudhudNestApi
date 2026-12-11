using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Collections.Concurrent;

namespace HudhudNestApi.Application.Listings.Translations.Quality;

/// <summary>
/// Local, deterministic inspection of the text a visitor is about to see (a translation, or the original when none is available)
/// against the language they read. It never calls a provider, never changes the text and never throws. Results are memoised per
/// (text hash, target, rules version), so a text is judged once per process however often a page is opened.
/// </summary>
public sealed class TranslationQualityInspector
{
    private const int MaxMemoEntries = 20_000;
    private readonly ConcurrentDictionary<string, QualityReport> _memo = new();

    public sealed record Evaluation(QualityReport Report, bool Computed, double Milliseconds);

    public QualityReport Inspect(string text, string target)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new QualityReport(FieldQuality.Clean, "none", target, [], 0);

        var (words, protectedSpans) = TextSegmenter.Split(text);
        var findings = SegmentClassifier.Classify(text, target, words).ToList();
        foreach (var p in protectedSpans)
            findings.Add(new SegmentFinding(p.Start, p.Length, SegmentClass.Protected, "neutral", null, 1.0, 1, null));

        FieldQuality quality;
        if (findings.Any(f => f.Class == SegmentClass.UnresolvedForeign)) quality = FieldQuality.Failed;
        else if (findings.Any(f => f.Class == SegmentClass.Uncertain)) quality = FieldQuality.NeedsReview;
        else if (findings.Any(f => f.Class == SegmentClass.LikelyName)) quality = FieldQuality.Partial;
        else quality = FieldQuality.Clean;

        return new QualityReport(quality, QualityReport.ProblemName(quality, findings), target, findings, words.Count + protectedSpans.Count);
    }

    /// <summary>Inspect with the memo. <see cref="Evaluation.Computed"/> is false when the answer came from the memo (so metrics count each text once).</summary>
    public Evaluation Evaluate(string text, string target, int qualityVersion, int glossaryVersion)
    {
        var key = $"{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))}|{target}|{qualityVersion}|{glossaryVersion}";
        if (_memo.TryGetValue(key, out var cached))
            return new Evaluation(cached, false, 0);

        var started = Stopwatch.GetTimestamp();
        var report = Inspect(text, target);
        var ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        // Bounded without a cache package: when full it starts over (a memo miss only costs one more local inspection).
        if (_memo.Count >= MaxMemoEntries) _memo.Clear();
        _memo[key] = report;
        return new Evaluation(report, true, ms);
    }
}
