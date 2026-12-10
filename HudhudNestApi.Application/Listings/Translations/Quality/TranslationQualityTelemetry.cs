using System.Diagnostics.Metrics;
using HudhudNestApi.Application.Common.Observability;

namespace HudhudNestApi.Application.Listings.Translations.Quality;

/// <summary>Counters of the log-only guardian. Labels are small closed sets: never a text, a listing id or a key.</summary>
public static class TranslationQualityTelemetry
{
    private static readonly Counter<long> Evaluations = ApplicationTelemetry.Meter.CreateCounter<long>(
        "hudhudnest.translation_quality.evaluations",
        description:
            "Fields the guardian judged (each distinct text once per process): decision = clean|partial|needs_review|failed " +
            "(what an enforcing policy WOULD decide; S1 never changes what is shown), would_fallback = true when that decision " +
            "would replace the field by a notice, shown = translation|original.");

    private static readonly Histogram<double> Duration = ApplicationTelemetry.Meter.CreateHistogram<double>(
        "hudhudnest.translation_quality.inspect_duration", unit: "ms", description: "Time of one local inspection.");

    public static void Record(string kind, string field, string target, string shown, QualityReport report, double milliseconds)
    {
        Evaluations.Add(1,
            new KeyValuePair<string, object?>("kind", kind),
            new KeyValuePair<string, object?>("field", field),
            new KeyValuePair<string, object?>("target", target),
            new KeyValuePair<string, object?>("shown", shown),
            new KeyValuePair<string, object?>("decision", report.Quality.ToString().ToLowerInvariant() is "needsreview" ? "needs_review" : report.Quality.ToString().ToLowerInvariant()),
            new KeyValuePair<string, object?>("problem", report.Problem),
            new KeyValuePair<string, object?>("would_fallback", report.WouldFallback ? "true" : "false"));
        Duration.Record(milliseconds);
    }
}
