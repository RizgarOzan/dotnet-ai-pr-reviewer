using DotnetAiPrReviewer.Core.Analysis;
using DotnetAiPrReviewer.Core.Models;

namespace DotnetAiPrReviewer.Tests;

public sealed class AnalyzerRuleTests
{
    private readonly RoslynPrAnalyzer _analyzer = new();

    // --- DPR001: async void ---

    [Fact]
    public async Task DPR001_DetectsAsyncVoidMethodAndLocalFunction()
    {
        const string code = """
            using System.Threading.Tasks;
            public class Worker
            {
                public async void RunBad()
                {
                    await Task.Delay(10);
                    async void LocalBad() => await Task.Delay(1);
                    LocalBad();
                }
            }
            """;

        var result = await _analyzer.AnalyzeSourceSnippetAsync(code);
        var dpr001 = result.Findings.Where(f => f.RuleId == "DPR001").ToList();

        Assert.Equal(2, dpr001.Count);
        Assert.All(dpr001, f => Assert.Equal(ReviewSeverity.Error, f.Severity));
    }

    [Fact]
    public async Task DPR001_AllowsAsyncTaskAndStandardEventHandlers()
    {
        const string code = """
            using System;
            using System.Threading.Tasks;
            public class CustomEventArgs : EventArgs {}
            public class ButtonView
            {
                public async Task LoadAsync() => await Task.Delay(1);
                public async void OnClicked(object? sender, EventArgs e) => await Task.Delay(1);
                public async void OnCustom(object? sender, CustomEventArgs e) => await Task.Delay(1);
            }
            """;

        var result = await _analyzer.AnalyzeSourceSnippetAsync(code);
        Assert.DoesNotContain(result.Findings, f => f.RuleId == "DPR001");
    }

    // --- DPR002: HttpClient misuse ---

    [Fact]
    public async Task DPR002_DetectsDirectHttpClientInstantiation()
    {
        const string code = """
            using System.Net.Http;
            using System.Threading.Tasks;
            public class ApiClient
            {
                public async Task<string> FetchAsync(string url)
                {
                    using var client = new HttpClient();
                    HttpClient other = new();
                    return await client.GetStringAsync(url) + await other.GetStringAsync(url);
                }
            }
            """;

        var result = await _analyzer.AnalyzeSourceSnippetAsync(code);
        var dpr002 = result.Findings.Where(f => f.RuleId == "DPR002").ToList();

        Assert.Equal(2, dpr002.Count);
        Assert.Contains(dpr002, f => f.Message.Contains("using", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task DPR002_AllowsStaticSharedHttpClient()
    {
        const string code = """
            using System.Net.Http;
            public class SharedClient
            {
                private static readonly HttpClient Shared = new HttpClient();
                public HttpClient Instance => Shared;
            }
            """;

        var result = await _analyzer.AnalyzeSourceSnippetAsync(code);
        Assert.DoesNotContain(result.Findings, f => f.RuleId == "DPR002");
    }

    // --- DPR003: IDisposable leaks ---

    [Fact]
    public async Task DPR003_DetectsUndisposedLocals()
    {
        const string code = """
            using System.IO;
            using System.Text.Json;
            using System.Threading;
            public class LeakSample
            {
                public string ReadFirstByte(string path)
                {
                    var fs = new FileStream(path, FileMode.Open);
                    var cts = new CancellationTokenSource();
                    var doc = JsonDocument.Parse("{}");
                    return doc.RootElement.ToString() + fs.Length + cts.IsCancellationRequested;
                }
            }
            """;

        var result = await _analyzer.AnalyzeSourceSnippetAsync(code);
        var dpr003 = result.Findings.Where(f => f.RuleId == "DPR003").ToList();

        Assert.Equal(3, dpr003.Count);
    }

    [Fact]
    public async Task DPR003_AllowsUsingDisposeAndOwnershipTransfer()
    {
        const string code = """
            using System.Collections.Generic;
            using System.IO;
            using System.Threading;
            public class CleanResources
            {
                private CancellationTokenSource? _fieldCts;

                public FileStream CreateAndReturn(string path)
                {
                    var fs = new FileStream(path, FileMode.Open);
                    return fs;
                }

                public string ReadCleanly(string path, List<CancellationTokenSource> tracked)
                {
                    using var stream = new FileStream(path, FileMode.Open);
                    var manual = new CancellationTokenSource();
                    manual.Dispose();

                    var transferred = new CancellationTokenSource();
                    tracked.Add(transferred);

                    var fieldOwned = new CancellationTokenSource();
                    _fieldCts = fieldOwned;

                    var wrappedInner = new FileStream(path, FileMode.Open);
                    using var reader = new StreamReader(wrappedInner);
                    return reader.ReadToEnd();
                }
            }
            """;

        var result = await _analyzer.AnalyzeSourceSnippetAsync(code);
        Assert.DoesNotContain(result.Findings, f => f.RuleId == "DPR003");
    }

    // --- DPR004: Null safety hazards ---

    [Fact]
    public async Task DPR004_DetectsUncheckedNullableValueAndRiskyNullForgiving()
    {
        const string code = """
            #nullable enable
            using System.Collections.Generic;
            using System.Linq;
            public class NullRisks
            {
                public int UncheckedNullable(int? count) => count.Value;

                public string RiskyAsCast(object input) => (input as string)!;

                public string RiskyFirstOrDefault(List<string> items) => items.FirstOrDefault()!;
            }
            """;

        var result = await _analyzer.AnalyzeSourceSnippetAsync(code);
        var dpr004 = result.Findings.Where(f => f.RuleId == "DPR004").ToList();

        Assert.Equal(3, dpr004.Count);
    }

    [Fact]
    public async Task DPR004_AllowsGuardedNullableAccess()
    {
        const string code = """
            public class SafeNulls
            {
                public int GuardedIf(int? x)
                {
                    if (x.HasValue)
                        return x.Value;
                    return 0;
                }

                public int GuardedEarlyReturn(int? x)
                {
                    if (!x.HasValue)
                        return -1;
                    return x.Value;
                }

                public int GuardedTernary(int? x) => x is not null ? x.Value : 0;

                public bool GuardedShortCircuit(int? x) => x.HasValue && x.Value > 10;

                public int GuardedPatternAndCoalesceAssign(int? x)
                {
                    if (x is int v && v > 0)
                        return x.Value;
                    x ??= 42;
                    return x.Value;
                }
            }
            """;

        var result = await _analyzer.AnalyzeSourceSnippetAsync(code);
        Assert.DoesNotContain(result.Findings, f => f.RuleId == "DPR004");
    }

    // --- DPR005: Sync-over-async ---

    [Fact]
    public async Task DPR005_DetectsBlockingCallsOnTasks()
    {
        const string code = """
            using System.Threading.Tasks;
            public class BlockingService
            {
                public int BlockAll(Task<int> t1, Task t2, ValueTask<int> vt)
                {
                    t2.Wait();
                    var a = t1.Result;
                    var b = vt.GetAwaiter().GetResult();
                    return a + b;
                }
            }
            """;

        var result = await _analyzer.AnalyzeSourceSnippetAsync(code);
        var dpr005 = result.Findings.Where(f => f.RuleId == "DPR005").ToList();

        Assert.Equal(3, dpr005.Count);
    }

    [Fact]
    public async Task DPR005_AllowsAwaitAndCompletedFastPath()
    {
        const string code = """
            using System.Threading.Tasks;
            public class AsyncService
            {
                public async Task<int> GoodAsync(Task<int> t)
                {
                    if (t.IsCompletedSuccessfully)
                        return t.Result;
                    return await t;
                }
            }
            """;

        var result = await _analyzer.AnalyzeSourceSnippetAsync(code);
        Assert.DoesNotContain(result.Findings, f => f.RuleId == "DPR005");
    }

    // --- DPR006: Empty catch blocks ---

    [Fact]
    public async Task DPR006_DetectsUncommentedEmptyCatchAndAllowsCommentedOrHandled()
    {
        const string code = """
            using System;
            public class CatchSamples
            {
                public void Bad()
                {
                    try { }
                    catch (Exception) { }
                }

                public void GoodCommented()
                {
                    try { }
                    catch (OperationCanceledException)
                    {
                        // Cancellation is expected during shutdown.
                    }
                }

                public void GoodHandled()
                {
                    try { }
                    catch (Exception ex)
                    {
                        Console.WriteLine(ex.Message);
                    }
                }

                public void GoodExceptionFilter()
                {
                    try { }
                    catch (Exception ex) when (Log(ex))
                    {
                    }
                }

                private static bool Log(Exception _) => false;
            }
            """;

        var result = await _analyzer.AnalyzeSourceSnippetAsync(code);
        var dpr006 = result.Findings.Where(f => f.RuleId == "DPR006").ToList();

        Assert.Single(dpr006);
    }

    // --- DPR007: SQL injection risk ---

    [Fact]
    public async Task DPR007_DetectsInterpolatedAndConcatenatedSql()
    {
        const string code = """
            public class FakeSqlCommand
            {
                public string CommandText { get; set; } = "";
            }
            public class SqlCommand
            {
                public SqlCommand(string sql) {}
            }
            public class Repo
            {
                public void RunBad(string userName)
                {
                    var cmd = new FakeSqlCommand();
                    cmd.CommandText = $"SELECT * FROM Users WHERE Name = '{userName}'";
                    var cmd2 = new SqlCommand("DELETE FROM Orders WHERE User = " + userName);
                }

                public void RunSafe()
                {
                    var cmd = new FakeSqlCommand();
                    cmd.CommandText = "SELECT * FROM Users WHERE Name = @name";
                    var cmd2 = new SqlCommand("DELETE FROM Orders WHERE Id = @id");
                }
            }
            """;

        var result = await _analyzer.AnalyzeSourceSnippetAsync(code);
        var dpr007 = result.Findings.Where(f => f.RuleId == "DPR007").ToList();

        Assert.Equal(2, dpr007.Count);
        Assert.All(dpr007, f => Assert.Equal(ReviewSeverity.Error, f.Severity));
    }

    // --- DPR008: String concatenation in loops ---

    [Fact]
    public async Task DPR008_DetectsStringConcatInLoopAndAllowsStringBuilder()
    {
        const string code = """
            using System.Text;
            public class Formatter
            {
                public string Bad(string[] items)
                {
                    string acc = "";
                    foreach (var item in items)
                    {
                        acc += item;
                    }
                    return acc;
                }

                public string Good(string[] items)
                {
                    var sb = new StringBuilder();
                    foreach (var item in items)
                    {
                        var local = item;
                        local += "!";
                        sb.Append(local);
                    }
                    return sb.ToString();
                }
            }
            """;

        var result = await _analyzer.AnalyzeSourceSnippetAsync(code);
        var dpr008 = result.Findings.Where(f => f.RuleId == "DPR008").ToList();

        Assert.Single(dpr008);
    }

    // --- Roslyn built-in nullable diagnostics (CS86xx) ---

    [Fact]
    public async Task RoslynNullableWarnings_AreSurfacedWhenEnabledAndSkippedWhenOff()
    {
        const string code = """
            #nullable enable
            public class NullableBugs
            {
                public int DerefNull(string? input) => input.Length;
                public string ReturnNull(string? input) => input;
            }
            """;

        var enabledResult = await _analyzer.AnalyzeSourceSnippetAsync(code, nullableMode: NullableAnalysisMode.Auto);
        Assert.Contains(enabledResult.Findings, f => f.RuleId == "CS8602" && f.IsCompilerNullableDiagnostic);
        Assert.Contains(enabledResult.Findings, f => f.RuleId == "CS8603" && f.IsCompilerNullableDiagnostic);

        var offResult = await _analyzer.AnalyzeSourceSnippetAsync(code, nullableMode: NullableAnalysisMode.Off);
        Assert.DoesNotContain(offResult.Findings, f => f.IsCompilerNullableDiagnostic);
    }
}
