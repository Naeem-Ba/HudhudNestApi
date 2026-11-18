using System.Diagnostics;
using System.Globalization;
using System.Text;
using HudhudNestApi.Application.Ai.Intent;
using HudhudNestApi.Application.Ai.Models;
using HudhudNestApi.Application.Tests.Ai.Eval;
using HudhudNestApi.Infrastructure.Ai;
using Microsoft.Extensions.DependencyInjection;

// Hudhud AI evaluation (doc 18): runs the 120 cases through the rules or through a self-hosted model and writes a
// Markdown report (accuracy as in part A, timings as in part B). Never run against production or a paid API:
// ChatModelOptions refuses hosted AI services, exactly as in the API.
//
//   dotnet run --project tools/HudhudNestApi.AiEval -- rules
//   dotnet run --project tools/HudhudNestApi.AiEval -- model --base-url http://127.0.0.1:8080 --label "Qwen3.5-4B Q4_K_M" [--parallel 1,2,4]
//   (key, if the host needs one: environment variable HUDHUD_AI_EVAL_KEY)

var arguments = args.ToList();
string? Option(string name)
{
    var index = arguments.IndexOf(name);
    return index >= 0 && index + 1 < arguments.Count ? arguments[index + 1] : null;
}

var mode = arguments.FirstOrDefault() ?? "rules";
var casesPath = Option("--cases") ?? Path.Combine(AppContext.BaseDirectory, "eval-cases.json");
var outPath = Option("--out") ?? $"hudhud-ai-eval-{mode}-{DateTime.UtcNow:yyyyMMdd-HHmm}.md";
var cases = AiEvalScorer.Load(casesPath).Cases;

if (mode == "rules")
{
    var rules = new RuleBasedIntentExtractor();
    var watch = Stopwatch.StartNew();
    var results = cases.Select(c => AiEvalScorer.Score(c, rules.Extract(c.Text))).ToList();
    watch.Stop();
    var summary = AiEvalScorer.Summarize(results);
    var report = AiEvalScorer.Report("Rule-based understanding (Stage 0)", results, summary)
                 + $"\nTime for all {cases.Count} cases: {watch.Elapsed.TotalMilliseconds:0} ms\n";
    await File.WriteAllTextAsync(outPath, report);
    Console.WriteLine($"Field accuracy {summary.FieldsCorrect}/{summary.FieldsChecked}, fully correct {summary.FullyCorrect}/{summary.Cases}. Report: {outPath}");
    return 0;
}

if (mode != "model")
{
    Console.Error.WriteLine("Usage: rules | model --base-url URL [--label NAME] [--parallel 1,2,4] [--cases FILE] [--out FILE]");
    return 2;
}

var options = new ChatModelOptions
{
    BaseUrl = Option("--base-url"),
    ApiKey = Environment.GetEnvironmentVariable("HUDHUD_AI_EVAL_KEY"),
    ModelName = Option("--label") ?? "local",
    TimeoutSeconds = int.Parse(Option("--timeout") ?? "120", CultureInfo.InvariantCulture),
    MaxConcurrency = 64,
    QueueWaitSeconds = 600
};
if (options.Validate() is { } invalid)
{
    Console.Error.WriteLine(invalid);
    return 2;
}

var services = new ServiceCollection();
services.AddHttpClient(OpenAiCompatibleChatProvider.HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan);
await using var provider = services.BuildServiceProvider();
using var model = new OpenAiCompatibleChatProvider(provider.GetRequiredService<IHttpClientFactory>(), options);
if (!await model.CheckHealthAsync(CancellationToken.None))
{
    Console.Error.WriteLine("The model host did not answer GET /health.");
    return 1;
}

async Task<(AiIntent? Intent, ChatResult Result, TimeSpan Elapsed)> AskAsync(string text)
{
    var started = Stopwatch.GetTimestamp();
    var result = await model.CompleteAsync(
        new ChatRequest(
            [new ChatMessage("system", ModelIntent.SystemPrompt), new ChatMessage("user", ModelIntent.BuildUserContent(text))],
            AiIntentResolver.MaxOutputTokens,
            ModelIntent.JsonSchema),
        CancellationToken.None);
    var elapsed = Stopwatch.GetElapsedTime(started);
    return (result.Failure is null ? ModelIntent.Parse(result.Text, text) : null, result, elapsed);
}

// Part A: accuracy, one request at a time (also the sequential timings of part B).
var scored = new List<AiEvalCaseResult>();
var latencies = new List<double>();
var failures = new Dictionary<string, int>(StringComparer.Ordinal);
long inputTokens = 0, outputTokens = 0;
foreach (var evalCase in cases)
{
    var (intent, result, elapsed) = await AskAsync(evalCase.Text);
    latencies.Add(elapsed.TotalMilliseconds);
    inputTokens += result.Usage?.InputTokens ?? 0;
    outputTokens += result.Usage?.OutputTokens ?? 0;
    if (intent is null)
    {
        var key = result.Failure?.ToString() ?? "InvalidOutput";
        failures[key] = failures.GetValueOrDefault(key) + 1;
        intent = new AiIntent { Kind = AiIntentKind.Unclear };
    }

    scored.Add(AiEvalScorer.Score(evalCase, intent));
    Console.Write('.');
}

Console.WriteLine();
var summaryA = AiEvalScorer.Summarize(scored);
var sb = new StringBuilder(AiEvalScorer.Report($"Model: {options.ModelName}", scored, summaryA));
sb.AppendLine();
sb.AppendLine("## Timings (one request at a time)");
sb.AppendLine();
sb.AppendLine(CultureInfo.InvariantCulture, $"- Valid answers: {cases.Count - failures.Values.Sum()}/{cases.Count}; failures: {(failures.Count == 0 ? "none" : string.Join(", ", failures.Select(f => $"{f.Key} {f.Value}")))}");
sb.AppendLine(CultureInfo.InvariantCulture, $"- Latency p50 {Percentile(latencies, 0.50):0} ms, p95 {Percentile(latencies, 0.95):0} ms, max {latencies.Max():0} ms");
var totalSeconds = latencies.Sum() / 1000.0;
sb.AppendLine(CultureInfo.InvariantCulture, $"- Tokens: {inputTokens} in, {outputTokens} out; {outputTokens / Math.Max(totalSeconds, 0.001):0.0} output tokens/s overall");

// Part B: parallel load with the first 24 cases.
foreach (var parallel in (Option("--parallel") ?? "1,2,4").Split(',').Select(p => int.Parse(p, CultureInfo.InvariantCulture)))
{
    var batch = cases.Take(24).ToList();
    var wall = Stopwatch.StartNew();
    var perRequest = new List<double>();
    using var gate = new SemaphoreSlim(parallel);
    await Task.WhenAll(batch.Select(async c =>
    {
        await gate.WaitAsync();
        try
        {
            var (_, _, elapsed) = await AskAsync(c.Text);
            lock (perRequest) perRequest.Add(elapsed.TotalMilliseconds);
        }
        finally
        {
            gate.Release();
        }
    }));
    wall.Stop();
    sb.AppendLine(CultureInfo.InvariantCulture,
        $"- {parallel} at a time: {batch.Count} requests in {wall.Elapsed.TotalSeconds:0.0} s ({batch.Count / wall.Elapsed.TotalHours:0} per hour), p50 {Percentile(perRequest, 0.5):0} ms, p95 {Percentile(perRequest, 0.95):0} ms");
}

await File.WriteAllTextAsync(outPath, sb.ToString());
Console.WriteLine($"Field accuracy {summaryA.FieldsCorrect}/{summaryA.FieldsChecked}, fully correct {summaryA.FullyCorrect}/{summaryA.Cases}. Report: {outPath}");
return 0;

static double Percentile(List<double> values, double p)
{
    if (values.Count == 0) return 0;
    var sorted = values.OrderBy(v => v).ToList();
    var index = (int)Math.Ceiling(p * sorted.Count) - 1;
    return sorted[Math.Clamp(index, 0, sorted.Count - 1)];
}
