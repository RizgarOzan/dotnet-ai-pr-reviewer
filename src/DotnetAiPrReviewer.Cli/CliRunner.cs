using DotnetAiPrReviewer.Analyzers;
using DotnetAiPrReviewer.Core.Analysis;
using DotnetAiPrReviewer.Core.Models;
using DotnetAiPrReviewer.Core.Reporting;

namespace DotnetAiPrReviewer.Cli;

public static class CliRunner
{
    public const string Version = "1.0.0";

    public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken cancellationToken = default)
    {
        var options = new AnalysisOptions();
        string? sarifPath = null;
        string? markdownPath = null;
        string? jsonPath = null;
        string failOn = "none";
        int maxConsoleFindings = 30;
        bool quiet = false;

        var startIndex = args.Length > 0 && args[0].Equals("analyze", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        for (var i = startIndex; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "-h":
                case "--help":
                    PrintHelp(stdout);
                    return 0;

                case "--version":
                    await stdout.WriteLineAsync($"dotnet-pr-review {Version}");
                    return 0;

                case "--rules":
                    PrintRules(stdout);
                    return 0;

                case "--path":
                case "-p":
                    if (!TryReadValue(args, ref i, out var pathVal, stderr, arg)) return 2;
                    options.TargetPath = pathVal;
                    break;

                case "--diff":
                case "-d":
                    if (!TryReadValue(args, ref i, out var diffVal, stderr, arg)) return 2;
                    options.DiffFilePath = diffVal;
                    break;

                case "--git-base":
                    if (!TryReadValue(args, ref i, out var baseVal, stderr, arg)) return 2;
                    options.GitBase = baseVal;
                    break;

                case "--git-head":
                    if (!TryReadValue(args, ref i, out var headVal, stderr, arg)) return 2;
                    options.GitHead = headVal;
                    break;

                case "--sarif":
                    if (!TryReadValue(args, ref i, out sarifPath, stderr, arg)) return 2;
                    break;

                case "--markdown":
                case "--md":
                    if (!TryReadValue(args, ref i, out markdownPath, stderr, arg)) return 2;
                    break;

                case "--json":
                    if (!TryReadValue(args, ref i, out jsonPath, stderr, arg)) return 2;
                    break;

                case "--nullable-mode":
                    if (!TryReadValue(args, ref i, out var nullMode, stderr, arg)) return 2;
                    options.NullableMode = nullMode.ToLowerInvariant() switch
                    {
                        "auto" => NullableAnalysisMode.Auto,
                        "enable" or "on" => NullableAnalysisMode.Enable,
                        "off" or "disable" => NullableAnalysisMode.Off,
                        _ => throw new ArgumentException($"Invalid --nullable-mode '{nullMode}'. Expected auto, enable, or off.")
                    };
                    break;

                case "--exclude":
                    if (!TryReadValue(args, ref i, out var excl, stderr, arg)) return 2;
                    options.ExcludeSubstrings.Add(excl);
                    break;

                case "--no-tests":
                    options.IncludeTestFiles = false;
                    break;

                case "--disable-rule":
                    if (!TryReadValue(args, ref i, out var disabledRule, stderr, arg)) return 2;
                    options.DisabledRules.Add(disabledRule);
                    break;

                case "--fail-on":
                    if (!TryReadValue(args, ref i, out failOn, stderr, arg)) return 2;
                    failOn = failOn.ToLowerInvariant();
                    if (failOn is not ("error" or "warning" or "note" or "none"))
                    {
                        await stderr.WriteLineAsync($"Invalid --fail-on value '{failOn}'. Expected error, warning, note, or none.");
                        return 2;
                    }
                    break;

                case "--max-findings":
                    if (!TryReadValue(args, ref i, out var maxStr, stderr, arg)) return 2;
                    if (!int.TryParse(maxStr, out maxConsoleFindings) || maxConsoleFindings < 0)
                    {
                        await stderr.WriteLineAsync($"Invalid --max-findings value '{maxStr}'.");
                        return 2;
                    }
                    break;

                case "--quiet":
                case "-q":
                    quiet = true;
                    break;

                default:
                    if (!arg.StartsWith('-'))
                    {
                        options.TargetPath = arg;
                    }
                    else
                    {
                        await stderr.WriteLineAsync($"Unknown option: {arg}. Run with --help for usage.");
                        return 2;
                    }
                    break;
            }
        }

        try
        {
            var analyzer = new RoslynPrAnalyzer();
            var result = await analyzer.AnalyzeAsync(options, cancellationToken);

            if (!string.IsNullOrWhiteSpace(sarifPath))
                await SarifReportWriter.WriteToFileAsync(result, sarifPath, cancellationToken);

            if (!string.IsNullOrWhiteSpace(markdownPath))
                await MarkdownReportWriter.WriteToFileAsync(result, markdownPath, cancellationToken);

            if (!string.IsNullOrWhiteSpace(jsonPath))
                await JsonReportWriter.WriteToFileAsync(result, jsonPath, cancellationToken);

            PrintConsoleReport(result, stdout, quiet, maxConsoleFindings, sarifPath, markdownPath, jsonPath);

            // Emit GitHub Actions outputs when running inside GitHub Actions
            var githubOutput = Environment.GetEnvironmentVariable("GITHUB_OUTPUT");
            if (!string.IsNullOrWhiteSpace(githubOutput))
            {
                await File.AppendAllTextAsync(
                    githubOutput,
                    $"findings-count={result.Findings.Count}\nerrors-count={result.ErrorCount}\nwarnings-count={result.WarningCount}\n",
                    cancellationToken);
            }

            return DetermineExitCode(result, failOn);
        }
        catch (Exception ex)
        {
            await stderr.WriteLineAsync($"Error: {ex.Message}");
            return 2;
        }
    }

    private static bool TryReadValue(string[] args, ref int index, out string value, TextWriter stderr, string flagName)
    {
        if (index + 1 >= args.Length)
        {
            stderr.WriteLine($"Missing value for {flagName}");
            value = string.Empty;
            return false;
        }
        value = args[++index];
        return true;
    }

    private static int DetermineExitCode(ReviewReport result, string failOn) => failOn switch
    {
        "error" => result.ErrorCount > 0 ? 1 : 0,
        "warning" => (result.ErrorCount + result.WarningCount) > 0 ? 1 : 0,
        "note" => result.Findings.Count > 0 ? 1 : 0,
        _ => 0
    };

    private static void PrintConsoleReport(
        ReviewReport result,
        TextWriter stdout,
        bool quiet,
        int maxFindings,
        string? sarifPath,
        string? markdownPath,
        string? jsonPath)
    {
        stdout.WriteLine($"dotnet-ai-pr-reviewer v{Version} (Roslyn C# Analyzer)");
        stdout.WriteLine($"Target   : {result.RootPath}");
        stdout.WriteLine($"Mode     : {(result.DiffMode ? $"PR diff ({result.ChangedFilesInDiff} files, {result.ChangedLinesInDiff} changed lines)" : "Full scan")}");
        stdout.WriteLine($"Scanned  : {result.FilesAnalyzed} / {result.FilesDiscovered} C# files ({result.ProjectsGrouped} project group(s), {result.TotalLinesScanned:N0} LOC) in {result.ElapsedMilliseconds} ms");
        stdout.WriteLine($"Findings : {result.Findings.Count} total ({result.ErrorCount} errors, {result.WarningCount} warnings, {result.NoteCount} notes)");

        if (result.CountsByRule.Count > 0)
        {
            var summary = string.Join(", ", result.CountsByRule.Select(kv => $"{kv.Key}={kv.Value}"));
            stdout.WriteLine($"By Rule  : {summary}");
        }

        if (!quiet && result.Findings.Count > 0)
        {
            stdout.WriteLine();
            var toDisplay = maxFindings == 0 ? result.Findings : result.Findings.Take(maxFindings).ToList();
            foreach (var f in toDisplay)
            {
                var sev = f.Severity.ToString().ToUpperInvariant().PadRight(7);
                stdout.WriteLine($"  [{sev}] {f.RuleId} {f.RelativePath}:{f.StartLine}:{f.StartColumn}");
                stdout.WriteLine($"            {f.Message}");
                if (!string.IsNullOrWhiteSpace(f.CodeSnippet))
                    stdout.WriteLine($"            > {f.CodeSnippet}");
            }

            if (result.Findings.Count > toDisplay.Count)
            {
                stdout.WriteLine($"  ... and {result.Findings.Count - toDisplay.Count} more finding(s). Use --max-findings 0 or --sarif to inspect all.");
            }
        }

        if (!string.IsNullOrWhiteSpace(sarifPath))
            stdout.WriteLine($"SARIF    : {Path.GetFullPath(sarifPath)}");
        if (!string.IsNullOrWhiteSpace(markdownPath))
            stdout.WriteLine($"Markdown : {Path.GetFullPath(markdownPath)}");
        if (!string.IsNullOrWhiteSpace(jsonPath))
            stdout.WriteLine($"JSON     : {Path.GetFullPath(jsonPath)}");
    }

    private static void PrintRules(TextWriter stdout)
    {
        stdout.WriteLine("Supported Roslyn Rules:");
        stdout.WriteLine();
        foreach (var rule in RuleCatalog.Metadata.Values.OrderBy(r => r.Id, StringComparer.OrdinalIgnoreCase))
        {
            stdout.WriteLine($"  {rule.Id,-7} [{rule.DefaultSeverity,-7}] ({rule.Category}) {rule.Title}");
            stdout.WriteLine($"          Fix: {rule.Remediation}");
        }
    }

    private static void PrintHelp(TextWriter stdout)
    {
        stdout.WriteLine($"""
            dotnet-ai-pr-reviewer v{Version} — Roslyn-powered C# PR static reviewer with SARIF 2.1.0 output

            Usage:
              dotnet-pr-review [analyze] [options]

            Options:
              -p, --path <dir|file>      Target directory or .cs file to analyze (default: .)
              -d, --diff <file.patch>    Unified git diff file; report only findings on changed lines
                  --git-base <ref>       Run 'git diff <base>...<head>' and scope findings to changed lines
                  --git-head <ref>       Head ref for --git-base (default: HEAD)
                  --sarif <file.sarif>   Write SARIF 2.1.0 report (GitHub Code Scanning compatible)
                  --markdown <file.md>   Write Markdown PR review summary
                  --json <file.json>     Write structured JSON report
                  --nullable-mode <mode> Compiler nullable checks: auto (default), enable, or off
                  --no-tests             Skip common test directories (*Tests, tests, test)
                  --exclude <substring>  Exclude files whose relative path contains substring (repeatable)
                  --disable-rule <ID>    Disable a rule by ID, e.g. DPR006 (repeatable)
                  --fail-on <level>      Exit 1 on findings >= level: error, warning, note, none (default: none)
                  --max-findings <N>     Max findings printed to stdout (0 = all, default: 30)
              -q, --quiet                Print summary only
                  --rules                List all supported rules and exit
                  --version              Print version and exit
              -h, --help                 Show this help message
            """);
    }
}
