using System.Diagnostics;
using System.Text.RegularExpressions;

namespace DotnetAiPrReviewer.Core.Diff;

public sealed partial class UnifiedDiffParser
{
    [GeneratedRegex(@"^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@", RegexOptions.Compiled)]
    private static partial Regex HunkHeaderRegex();

    /// <summary>
    /// Parses a unified diff string and returns a mapping of normalized relative file paths
    /// (forward slashes, no leading a/ or b/) to the set of 1-based added/modified line numbers in the new version.
    /// </summary>
    public static Dictionary<string, HashSet<int>> Parse(string diffText)
    {
        var result = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(diffText))
            return result;

        string? currentFile = null;
        int currentNewLine = 0;
        bool inHunk = false;

        using var reader = new StringReader(diffText);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                currentFile = null;
                inHunk = false;
                continue;
            }

            if (line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                inHunk = false;
                var rawPath = line[4..].Trim();
                // Strip optional timestamp after tab
                var tabIdx = rawPath.IndexOf('\t');
                if (tabIdx >= 0)
                    rawPath = rawPath[..tabIdx].Trim();

                if (rawPath == "/dev/null")
                {
                    currentFile = null;
                    continue;
                }

                currentFile = NormalizePath(rawPath);
                if (!result.ContainsKey(currentFile))
                    result[currentFile] = new HashSet<int>();
                continue;
            }

            if (line.StartsWith("--- ", StringComparison.Ordinal))
                continue;

            var hunkMatch = HunkHeaderRegex().Match(line);
            if (hunkMatch.Success)
            {
                currentNewLine = int.Parse(hunkMatch.Groups[1].Value);
                inHunk = currentFile is not null;
                continue;
            }

            if (!inHunk || currentFile is null)
                continue;

            if (line.StartsWith('+') && !line.StartsWith("+++", StringComparison.Ordinal))
            {
                result[currentFile].Add(currentNewLine);
                currentNewLine++;
            }
            else if (line.StartsWith('-') && !line.StartsWith("---", StringComparison.Ordinal))
            {
                // Deleted line does not advance new file line counter
            }
            else if (line.StartsWith('\\'))
            {
                // "\ No newline at end of file"
            }
            else
            {
                // Context line
                currentNewLine++;
            }
        }

        return result;
    }

    public static string NormalizePath(string path)
    {
        var normalized = path.Trim().Trim('"').Replace('\\', '/');
        if (normalized.StartsWith("b/", StringComparison.Ordinal) ||
            normalized.StartsWith("a/", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }
        while (normalized.StartsWith("./", StringComparison.Ordinal))
            normalized = normalized[2..];
        return normalized;
    }

    public static async Task<string> RunGitDiffAsync(string workingDirectory, string gitBase, string? gitHead = null, CancellationToken cancellationToken = default)
    {
        var head = string.IsNullOrWhiteSpace(gitHead) ? "HEAD" : gitHead;

        var rangeArgs = new[] { "diff", "--unified=0", "--no-color", $"{gitBase}...{head}" };
        var (exitCode, stdout, stderr) = await ExecuteGitAsync(workingDirectory, rangeArgs, cancellationToken);
        if (exitCode == 0)
            return stdout;

        // Fallback to two-dot diff when merge-base is unavailable (e.g., shallow clone)
        var fallbackArgs = new[] { "diff", "--unified=0", "--no-color", gitBase, head };
        var (fbExit, fbOut, fbErr) = await ExecuteGitAsync(workingDirectory, fallbackArgs, cancellationToken);
        if (fbExit == 0)
            return fbOut;

        throw new InvalidOperationException($"git diff failed (exit {fbExit}): {fbErr.Trim()} ({stderr.Trim()})");
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> ExecuteGitAsync(
        string workingDirectory,
        IEnumerable<string> arguments,
        CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start git process.");

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);

        return (process.ExitCode, await stdoutTask, await stderrTask);
    }
}
