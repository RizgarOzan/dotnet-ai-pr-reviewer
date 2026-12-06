namespace DotnetAiPrReviewer.Core.Models;

public enum ReviewSeverity
{
    Note = 0,
    Warning = 1,
    Error = 2
}

public enum NullableAnalysisMode
{
    Auto,
    Enable,
    Off
}

public sealed record ReviewFinding(
    string RuleId,
    string RuleTitle,
    string Category,
    ReviewSeverity Severity,
    string Message,
    string Recommendation,
    string HelpUri,
    string FilePath,
    string RelativePath,
    int StartLine,
    int StartColumn,
    int EndLine,
    int EndColumn,
    string CodeSnippet,
    string Fingerprint,
    bool IsCompilerNullableDiagnostic);

public sealed class AnalysisOptions
{
    public string TargetPath { get; set; } = ".";
    public string? DiffFilePath { get; set; }
    public string? DiffContent { get; set; }
    public string? GitBase { get; set; }
    public string? GitHead { get; set; }
    public NullableAnalysisMode NullableMode { get; set; } = NullableAnalysisMode.Auto;
    public HashSet<string> DisabledRules { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> ExcludeSubstrings { get; set; } = [];
    public bool IncludeTestFiles { get; set; } = true;
}

public sealed class ReviewReport
{
    public required string RootPath { get; init; }
    public required IReadOnlyList<ReviewFinding> Findings { get; init; }
    public int FilesDiscovered { get; init; }
    public int FilesAnalyzed { get; init; }
    public int ProjectsGrouped { get; init; }
    public long TotalLinesScanned { get; init; }
    public long ElapsedMilliseconds { get; init; }
    public bool DiffMode { get; init; }
    public int ChangedFilesInDiff { get; init; }
    public int ChangedLinesInDiff { get; init; }

    public int ErrorCount => Findings.Count(f => f.Severity == ReviewSeverity.Error);
    public int WarningCount => Findings.Count(f => f.Severity == ReviewSeverity.Warning);
    public int NoteCount => Findings.Count(f => f.Severity == ReviewSeverity.Note);

    public IReadOnlyDictionary<string, int> CountsByRule =>
        Findings
            .GroupBy(f => f.RuleId, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
}
