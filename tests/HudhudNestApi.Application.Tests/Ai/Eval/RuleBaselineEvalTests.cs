using HudhudNestApi.Application.Ai.Intent;
using Xunit;
using Xunit.Abstractions;

namespace HudhudNestApi.Application.Tests.Ai.Eval;

/// <summary>
/// The rule-based understanding (Stage 0) measured on the shared evaluation set (doc 18). The floors below are the
/// measured baseline, so a change to the rules may not make them worse; a model is judged against the same set with
/// tools/HudhudNestApi.AiEval.
/// </summary>
public sealed class RuleBaselineEvalTests
{
    private readonly ITestOutputHelper _output;

    public RuleBaselineEvalTests(ITestOutputHelper output) => _output = output;

    private static string CasesPath => Path.Combine(AppContext.BaseDirectory, "Ai", "Eval", "eval-cases.json");

    [Fact]
    public void Case_file_has_the_planned_120_cases_with_unique_ids()
    {
        var file = AiEvalScorer.Load(CasesPath);
        Assert.Equal(120, file.Cases.Count);
        Assert.Equal(file.Cases.Count, file.Cases.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.All(file.Cases, c => Assert.All(c.Expected.Keys, k => Assert.Contains(k, AiEvalScorer.Fields)));
    }

    [Fact]
    public void Rules_do_not_fall_below_the_measured_baseline()
    {
        var extractor = new RuleBasedIntentExtractor();
        var file = AiEvalScorer.Load(CasesPath);
        var results = file.Cases.Select(c => AiEvalScorer.Score(c, extractor.Extract(c.Text))).ToList();
        var summary = AiEvalScorer.Summarize(results);
        _output.WriteLine(AiEvalScorer.Report("Rule-based understanding (Stage 0)", results, summary));

        var reportPath = Environment.GetEnvironmentVariable("HUDHUD_AI_EVAL_REPORT");
        if (!string.IsNullOrWhiteSpace(reportPath))
            File.WriteAllText(reportPath, AiEvalScorer.Report("Rule-based understanding (Stage 0)", results, summary));

        Assert.True(summary.FieldsCorrect >= MinFieldsCorrect, $"Field accuracy fell to {summary.FieldsCorrect}/{summary.FieldsChecked}.");
        Assert.True(summary.FullyCorrect >= MinFullyCorrect, $"Fully correct cases fell to {summary.FullyCorrect}/{summary.Cases}.");
        Assert.True(summary.Invented <= MaxInvented, $"Invented fields rose to {summary.Invented}.");
    }

    // Measured 2026-11-18 (469/500 fields, 88/120 cases, 9 invented). Raise these when the rules improve; never lower
    // them to make a change pass.
    private const int MinFieldsCorrect = 469;
    private const int MinFullyCorrect = 88;
    private const int MaxInvented = 9;
}
