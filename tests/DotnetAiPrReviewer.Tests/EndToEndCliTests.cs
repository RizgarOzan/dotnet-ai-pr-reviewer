using System.Diagnostics;
using System.Text.Json;
using DotnetAiPrReviewer.Cli;

namespace DotnetAiPrReviewer.Tests;

public sealed class EndToEndCliTests : IDisposable
{
    private readonly string _tempDir;

    public EndToEndCliTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"dpr-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup races
        }
    }

    [Fact]
    public async Task Cli_DiffModeOnlyReportsChangedLinesAndWritesSarifMarkdownJson()
    {
        var srcDir = Path.Combine(_tempDir, "src");
        Directory.CreateDirectory(srcDir);

        var filePath = Path.Combine(srcDir, "Service.cs");
        await File.WriteAllTextAsync(filePath, """
            using System.Net.Http;
            using System.Threading.Tasks;

            public class Service
            {
                public async void LegacyBugNotInDiff()
                {
                    await Task.Delay(1);
                }

                public async Task<string> NewlyAddedMethod()
                {
                    using var client = new HttpClient();
                    return await client.GetStringAsync("https://example.com");
                }
            }
            """);

        // Diff only touches line 13 (new HttpClient()), NOT line 6 (LegacyBugNotInDiff)
        var diffPath = Path.Combine(_tempDir, "pr.patch");
        await File.WriteAllTextAsync(diffPath, """
            diff --git a/src/Service.cs b/src/Service.cs
            --- a/src/Service.cs
            +++ b/src/Service.cs
            @@ -11,0 +11,5 @@ public class Service
            +    public async Task<string> NewlyAddedMethod()
            +    {
            +        using var client = new HttpClient();
            +        return await client.GetStringAsync("https://example.com");
            +    }
            """);

        var sarifOut = Path.Combine(_tempDir, "out.sarif");
        var mdOut = Path.Combine(_tempDir, "out.md");
        var jsonOut = Path.Combine(_tempDir, "out.json");

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await CliRunner.RunAsync(
            [
                "--path", _tempDir,
                "--diff", diffPath,
                "--sarif", sarifOut,
                "--markdown", mdOut,
                "--json", jsonOut,
                "--fail-on", "warning"
            ],
            stdout,
            stderr);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, stderr.ToString());
        Assert.True(File.Exists(sarifOut));
        Assert.True(File.Exists(mdOut));
        Assert.True(File.Exists(jsonOut));

        using var sarifDoc = JsonDocument.Parse(await File.ReadAllTextAsync(sarifOut));
        var results = sarifDoc.RootElement.GetProperty("runs")[0].GetProperty("results");

        // Only DPR002 on line 13 should be reported; DPR001 on line 6 was NOT in the diff
        Assert.Equal(1, results.GetArrayLength());
        Assert.Equal("DPR002", results[0].GetProperty("ruleId").GetString());
    }

    [Fact]
    public async Task Cli_GitBaseModeScansOnlyPrCommitChanges()
    {
        RunGit(_tempDir, "init");
        RunGit(_tempDir, "config user.email test@example.com");
        RunGit(_tempDir, "config user.name TestUser");

        var filePath = Path.Combine(_tempDir, "Worker.cs");
        await File.WriteAllTextAsync(filePath, """
            using System.Threading.Tasks;
            public class Worker
            {
                public async void PreExistingIssue() => await Task.Delay(1);
            }
            """);

        RunGit(_tempDir, "add .");
        RunGit(_tempDir, "commit -m initial");

        await File.WriteAllTextAsync(filePath, """
            using System.Threading.Tasks;
            public class Worker
            {
                public async void PreExistingIssue() => await Task.Delay(1);

                public void AddedInPr(Task<int> t)
                {
                    _ = t.Result;
                }
            }
            """);

        RunGit(_tempDir, "add .");
        RunGit(_tempDir, "commit -m add-blocking-call");

        var sarifOut = Path.Combine(_tempDir, "git-pr.sarif");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await CliRunner.RunAsync(
            ["--path", _tempDir, "--git-base", "HEAD~1", "--git-head", "HEAD", "--sarif", sarifOut, "--fail-on", "error"],
            stdout,
            stderr);

        // DPR005 is Warning (not Error), and pre-existing DPR001 Error is outside the diff, so --fail-on error returns 0!
        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr.ToString());

        using var sarifDoc = JsonDocument.Parse(await File.ReadAllTextAsync(sarifOut));
        var results = sarifDoc.RootElement.GetProperty("runs")[0].GetProperty("results");
        Assert.Equal(1, results.GetArrayLength());
        Assert.Equal("DPR005", results[0].GetProperty("ruleId").GetString());
    }

    private static void RunGit(string workingDir, string arguments)
    {
        var psi = new ProcessStartInfo("git", arguments)
        {
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        using var proc = Process.Start(psi)!;
        proc.WaitForExit();
        Assert.Equal(0, proc.ExitCode);
    }
}
