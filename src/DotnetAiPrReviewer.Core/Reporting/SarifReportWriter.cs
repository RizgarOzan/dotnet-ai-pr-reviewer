using System.Text.Json;
using System.Text.Json.Serialization;
using DotnetAiPrReviewer.Analyzers;
using DotnetAiPrReviewer.Core.Models;

namespace DotnetAiPrReviewer.Core.Reporting;

public static class SarifReportWriter
{
    public const string SarifSchemaUri = "https://json.schemastore.org/sarif-2.1.0.json";
    public const string SarifVersion = "2.1.0";
    public const string ToolName = "dotnet-ai-pr-reviewer";
    public const string ToolVersion = "1.0.0";
    public const string ToolInformationUri = "https://github.com/RizgarOzan/dotnet-ai-pr-reviewer";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string Serialize(ReviewReport result)
    {
        var usedRuleIds = new HashSet<string>(result.Findings.Select(f => f.RuleId), StringComparer.OrdinalIgnoreCase);

        // Include all core DPR rules + any triggered Roslyn CS86xx rules
        var rulesList = RuleCatalog.Metadata.Values
            .Where(r => r.Id.StartsWith("DPR", StringComparison.OrdinalIgnoreCase) || usedRuleIds.Contains(r.Id))
            .OrderBy(r => r.Id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var ruleIndexById = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < rulesList.Count; i++)
            ruleIndexById[rulesList[i].Id] = i;

        var sarifRules = rulesList.Select(r => new
        {
            id = r.Id,
            name = r.Title.Replace(" ", string.Empty),
            shortDescription = new { text = r.Title },
            fullDescription = new { text = r.ShortDescription },
            helpUri = r.HelpUri,
            help = new
            {
                text = r.Remediation,
                markdown = $"**{r.Id}: {r.Title}**\n\n{r.ShortDescription}\n\n**Recommended fix:** {r.Remediation}"
            },
            defaultConfiguration = new
            {
                level = ToSarifLevel(r.DefaultSeverity switch
                {
                    Microsoft.CodeAnalysis.DiagnosticSeverity.Error => ReviewSeverity.Error,
                    Microsoft.CodeAnalysis.DiagnosticSeverity.Warning => ReviewSeverity.Warning,
                    _ => ReviewSeverity.Note
                })
            },
            properties = new
            {
                category = r.Category,
                tags = r.Tags,
                precision = "high"
            }
        }).ToList();

        var sarifResults = result.Findings.Select(f => new
        {
            ruleId = f.RuleId,
            ruleIndex = ruleIndexById.TryGetValue(f.RuleId, out var idx) ? idx : (int?)null,
            level = ToSarifLevel(f.Severity),
            message = new
            {
                text = $"{f.Message} Suggested fix: {f.Recommendation}"
            },
            locations = new[]
            {
                new
                {
                    physicalLocation = new
                    {
                        artifactLocation = new
                        {
                            uri = f.RelativePath,
                            uriBaseId = "%SRCROOT%"
                        },
                        region = new
                        {
                            startLine = f.StartLine,
                            startColumn = f.StartColumn,
                            endLine = f.EndLine,
                            endColumn = f.EndColumn,
                            snippet = string.IsNullOrEmpty(f.CodeSnippet) ? null : new { text = f.CodeSnippet }
                        }
                    }
                }
            },
            partialFingerprints = new Dictionary<string, string>
            {
                ["primaryLocationLineHash"] = f.Fingerprint
            }
        }).ToList();

        var document = new Dictionary<string, object>
        {
            ["$schema"] = SarifSchemaUri,
            ["version"] = SarifVersion,
            ["runs"] = new[]
            {
                new
                {
                    tool = new
                    {
                        driver = new
                        {
                            name = ToolName,
                            semanticVersion = ToolVersion,
                            informationUri = ToolInformationUri,
                            rules = sarifRules
                        }
                    },
                    invocations = new[]
                    {
                        new
                        {
                            executionSuccessful = true,
                            properties = new
                            {
                                filesDiscovered = result.FilesDiscovered,
                                filesAnalyzed = result.FilesAnalyzed,
                                totalLinesScanned = result.TotalLinesScanned,
                                elapsedMilliseconds = result.ElapsedMilliseconds,
                                diffMode = result.DiffMode
                            }
                        }
                    },
                    results = sarifResults
                }
            }
        };

        return JsonSerializer.Serialize(document, JsonOptions);
    }

    public static async Task WriteToFileAsync(ReviewReport result, string outputPath, CancellationToken cancellationToken = default)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var json = Serialize(result);
        await File.WriteAllTextAsync(outputPath, json, cancellationToken);
    }

    private static string ToSarifLevel(ReviewSeverity severity) => severity switch
    {
        ReviewSeverity.Error => "error",
        ReviewSeverity.Warning => "warning",
        _ => "note"
    };
}
