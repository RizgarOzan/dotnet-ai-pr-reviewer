using System.Text.Json;
using DotnetAiPrReviewer.Core.Analysis;
using DotnetAiPrReviewer.Core.Reporting;

namespace DotnetAiPrReviewer.Tests;

public sealed class SarifAndMarkdownReportTests
{
    [Fact]
    public async Task SarifOutput_ConformsToSarif210Structure()
    {
        const string code = """
            #nullable enable
            using System.Net.Http;
            using System.Threading.Tasks;
            public class Demo
            {
                public async void BadHandler()
                {
                    using var client = new HttpClient();
                    var html = client.GetStringAsync("https://example.com").Result;
                    _ = html.Length;
                }
            }
            """;

        var analyzer = new RoslynPrAnalyzer();
        var report = await analyzer.AnalyzeSourceSnippetAsync(code, virtualFilePath: "src/Demo.cs");
        var sarifJson = SarifReportWriter.Serialize(report);

        using var doc = JsonDocument.Parse(sarifJson);
        var root = doc.RootElement;

        Assert.Equal(SarifReportWriter.SarifSchemaUri, root.GetProperty("$schema").GetString());
        Assert.Equal("2.1.0", root.GetProperty("version").GetString());

        var run = root.GetProperty("runs")[0];
        var driver = run.GetProperty("tool").GetProperty("driver");
        Assert.Equal("dotnet-ai-pr-reviewer", driver.GetProperty("name").GetString());
        Assert.True(driver.GetProperty("rules").GetArrayLength() >= 8);

        var results = run.GetProperty("results");
        Assert.True(results.GetArrayLength() >= 3);

        var ruleIds = results.EnumerateArray().Select(r => r.GetProperty("ruleId").GetString()).ToHashSet();
        Assert.Contains("DPR001", ruleIds);
        Assert.Contains("DPR002", ruleIds);
        Assert.Contains("DPR005", ruleIds);

        var firstResult = results[0];
        var region = firstResult.GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("region");
        Assert.True(region.GetProperty("startLine").GetInt32() >= 1);
        Assert.True(region.GetProperty("startColumn").GetInt32() >= 1);
        Assert.False(string.IsNullOrWhiteSpace(firstResult.GetProperty("partialFingerprints").GetProperty("primaryLocationLineHash").GetString()));
    }

    [Fact]
    public async Task MarkdownReport_RendersSummaryAndRuleTable()
    {
        const string code = """
            using System.Threading.Tasks;
            public class Sample
            {
                public async void FireAndForget() => await Task.Delay(1);
            }
            """;

        var analyzer = new RoslynPrAnalyzer();
        var report = await analyzer.AnalyzeSourceSnippetAsync(code, virtualFilePath: "Sample.cs");
        var md = MarkdownReportWriter.Render(report);

        Assert.Contains("## dotnet-ai-pr-reviewer Report", md);
        Assert.Contains("| `DPR001` | 1 |", md);
        Assert.Contains("Sample.cs:4", md);
    }
}
