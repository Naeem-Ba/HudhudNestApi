using Xunit;
using System.Text.RegularExpressions;

namespace HudhudNestApi.Observability.Tests;

/// <summary>
/// QA Phase 21 (P21-D01, P21-D03): an alert rule nobody owns, or one in a file Prometheus never loads, is worse than no
/// rule because it looks like coverage. These checks keep both from coming back.
/// </summary>
public sealed class AlertRuleHygieneTests
{
    private static readonly Regex AlertName = new(@"^\s*-\s*alert:\s*(\S+)", RegexOptions.Compiled);

    [Fact]
    public void Every_alert_has_an_owner_and_a_runbook()
    {
        var problems = new List<string>();
        foreach (var file in RuleFiles())
        {
            foreach (var (name, block) in AlertBlocks(file))
            {
                if (!Regex.IsMatch(block, @"\bowner:\s*\S+"))
                    problems.Add($"{Path.GetFileName(file)}: {name} has no owner label");
                if (!Regex.IsMatch(block, @"runbook_url:\s*\S+"))
                    problems.Add($"{Path.GetFileName(file)}: {name} has no runbook_url");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Every_runbook_file_an_alert_points_to_exists()
    {
        var root = RepositoryRoot();
        var missing = new List<string>();
        foreach (var file in RuleFiles())
        {
            foreach (Match match in Regex.Matches(File.ReadAllText(file), @"runbook_url:\s*(\S+)"))
            {
                var path = match.Groups[1].Value.Split('#')[0];
                if (!File.Exists(Path.Combine(root, path)))
                    missing.Add($"{Path.GetFileName(file)}: {path}");
            }
        }

        Assert.True(missing.Count == 0, string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void Every_runbook_anchor_has_a_heading()
    {
        var root = RepositoryRoot();
        var missing = new List<string>();
        foreach (var file in RuleFiles())
        {
            foreach (Match match in Regex.Matches(File.ReadAllText(file), @"runbook_url:\s*(\S+)#(\S+)"))
            {
                var document = Path.Combine(root, match.Groups[1].Value);
                var anchor = match.Groups[2].Value;
                var headings = File.ReadAllLines(document)
                    .Where(line => line.StartsWith("## ", StringComparison.Ordinal))
                    .SelectMany(line => line[3..].Split('/').Select(part => part.Trim().ToLowerInvariant()));
                if (!headings.Contains(anchor))
                    missing.Add($"{Path.GetFileName(file)}: #{anchor} not a heading of {match.Groups[1].Value}");
            }
        }

        Assert.True(missing.Count == 0, string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void No_alert_rules_live_outside_the_directory_prometheus_loads()
    {
        var root = RepositoryRoot();
        var loaded = Path.GetFullPath(Path.Combine(root, "observability", "prometheus", "rules"));
        var stray = Directory.EnumerateFiles(Path.Combine(root, "observability"), "*.yml", SearchOption.AllDirectories)
            .Where(file => !Path.GetFullPath(file).StartsWith(loaded, StringComparison.Ordinal))
            .Where(file => File.ReadAllLines(file).Any(line => AlertName.IsMatch(line)))
            .ToList();

        Assert.True(stray.Count == 0, "Alert rules Prometheus would never load: " + string.Join(", ", stray));
    }

    private static IEnumerable<string> RuleFiles() =>
        Directory.EnumerateFiles(
            Path.Combine(RepositoryRoot(), "observability", "prometheus", "rules"), "*.yml");

    private static IEnumerable<(string Name, string Block)> AlertBlocks(string file)
    {
        var lines = File.ReadAllLines(file);
        for (var i = 0; i < lines.Length; i++)
        {
            var match = AlertName.Match(lines[i]);
            if (!match.Success)
                continue;

            var end = i + 1;
            while (end < lines.Length && !AlertName.IsMatch(lines[end]))
                end++;
            yield return (match.Groups[1].Value, string.Join('\n', lines[i..end]));
        }
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "HudhudNestApi.sln")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
