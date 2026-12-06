using System.Text;
using System.Text.Json;
using DotnetAiPrReviewer.Core.Models;

namespace DotnetAiPrReviewer.Core.Reporting;

public static class MarkdownReportWriter
{
    public static string Render(ReviewReport result, int maxDetailedFindings = 50)
    {
        var sb = new StringBuilder();
        sb.AppendLine("## dotnet-ai-pr-reviewer Report");
        sb.AppendLine();

        var modeLabel = result.DiffMode
            ? $"PR diff ({result.ChangedFilesInDiff} changed file(s), {result.ChangedLinesInDiff} added/modified line(s))"
            : "Full repository scan";

        sb.AppendLine($"- **Mode:** {modeLabel}");
        sb.AppendLine($"- **Files analyzed:** {result.FilesAnalyzed} / {result.FilesDiscovered} C# files ({result.TotalLinesScanned:N0} LOC)");
        sb.AppendLine($"- **Duration:** {result.ElapsedMilliseconds} ms");
        sb.AppendLine($"- **Findings:** **{result.Findings.Count}** total (`{result.ErrorCount}` errors, `{result.WarningCount}` warnings, `{result.NoteCount}` notes)");
        sb.AppendLine();

        if (result.Findings.Count == 0)
        {
            sb.AppendLine("No issues detected by Roslyn analyzers.");
            return sb.ToString();
        }

        sb.AppendLine("### Findings by Rule");
        sb.AppendLine();
        sb.AppendLine("| Rule | Count |");
        sb.AppendLine("|------|------:|");
        foreach (var kvp in result.CountsByRule)
        {
            sb.AppendLine($"| `{kvp.Key}` | {kvp.Value} |");
        }
        sb.AppendLine();

        sb.AppendLine("### Detailed Findings");
        sb.AppendLine();

        var displayed = result.Findings.Take(maxDetailedFindings).ToList();
        foreach (var finding in displayed)
        {
            var badge = finding.Severity switch
            {
                ReviewSeverity.Error => "ERROR",
                ReviewSeverity.Warning => "WARNING",
                _ => "NOTE"
            };

            sb.AppendLine($"- **[{badge}] `{finding.RuleId}`** `{finding.RelativePath}:{finding.StartLine}` — {finding.Message}");
            if (!string.IsNullOrWhiteSpace(finding.CodeSnippet))
            {
                sb.AppendLine($"  ```csharp");
                sb.AppendLine($"  {finding.CodeSnippet}");
                sb.AppendLine($"  ```");
            }
            sb.AppendLine($"  > **Recommendation:** {finding.Recommendation}");
        }

        if (result.Findings.Count > displayed.Count)
        {
            sb.AppendLine();
            sb.AppendLine($"_Showing {displayed.Count} of {result.Findings.Count} findings. See the SARIF report for the complete list._");
        }

        return sb.ToString();
    }

    public static async Task WriteToFileAsync(ReviewReport result, string outputPath, CancellationToken cancellationToken = default)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        await File.WriteAllTextAsync(outputPath, Render(result), cancellationToken);
    }
}

public static class JsonReportWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string Serialize(ReviewReport result) => JsonSerializer.Serialize(result, JsonOptions);

    public static async Task WriteToFileAsync(ReviewReport result, string outputPath, CancellationToken cancellationToken = default)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        await File.WriteAllTextAsync(outputPath, Serialize(result), cancellationToken);
    }
}
