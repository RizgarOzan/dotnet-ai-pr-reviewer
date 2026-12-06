using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DotnetAiPrReviewer.Analyzers;
using DotnetAiPrReviewer.Core.Diff;
using DotnetAiPrReviewer.Core.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DotnetAiPrReviewer.Core.Analysis;

public sealed partial class RoslynPrAnalyzer
{
    private static readonly Lazy<ImmutableArray<MetadataReference>> PlatformReferences = new(LoadPlatformReferences);

    private static readonly HashSet<string> ExcludedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", ".git", ".vs", ".idea", "node_modules", "packages", "TestResults", "artifacts"
    };

    private static readonly string[] GeneratedFileSuffixes =
    [
        ".g.cs", ".g.i.cs", ".designer.cs", ".generated.cs", ".assemblyattributes.cs", "globalusings.g.cs"
    ];

    [GeneratedRegex(@"<Nullable>\s*enable\s*</Nullable>", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex NullableEnableTagRegex();

    public async Task<ReviewReport> AnalyzeAsync(AnalysisOptions options, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();

        var fullTarget = Path.GetFullPath(options.TargetPath);
        var isSingleFile = File.Exists(fullTarget);
        var rootPath = isSingleFile ? (Path.GetDirectoryName(fullTarget) ?? fullTarget) : fullTarget;

        if (!isSingleFile && !Directory.Exists(rootPath))
            throw new DirectoryNotFoundException($"Target path not found: {fullTarget}");

        // Load unified diff if requested
        Dictionary<string, HashSet<int>>? diffMap = null;
        if (!string.IsNullOrWhiteSpace(options.DiffContent))
        {
            diffMap = UnifiedDiffParser.Parse(options.DiffContent);
        }
        else if (!string.IsNullOrWhiteSpace(options.DiffFilePath))
        {
            var diffText = await File.ReadAllTextAsync(options.DiffFilePath, cancellationToken);
            diffMap = UnifiedDiffParser.Parse(diffText);
        }
        else if (!string.IsNullOrWhiteSpace(options.GitBase))
        {
            var diffText = await UnifiedDiffParser.RunGitDiffAsync(rootPath, options.GitBase, options.GitHead, cancellationToken);
            diffMap = UnifiedDiffParser.Parse(diffText);
        }

        var diffMode = diffMap is not null;

        // Discover C# files
        var discoveredFiles = isSingleFile
            ? new List<string> { fullTarget }
            : DiscoverCSharpFiles(rootPath, options);

        List<string> filesToAnalyze;
        if (diffMode && diffMap is not null)
        {
            filesToAnalyze = discoveredFiles
                .Where(f =>
                {
                    var rel = ToNormalizedRelativePath(rootPath, f);
                    return diffMap.TryGetValue(rel, out var lines) && lines.Count > 0;
                })
                .ToList();
        }
        else
        {
            filesToAnalyze = discoveredFiles;
        }

        // Group files by nearest enclosing .csproj so multi-project repos compile cleanly
        var projectGroups = GroupFilesByNearestProject(rootPath, filesToAnalyze);

        var analyzers = RuleCatalog.CreateAllAnalyzers();
        var findings = new ConcurrentBag<ReviewFinding>();
        long totalLines = 0;

        foreach (var group in projectGroups)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var trees = new List<SyntaxTree>(group.Files.Count);
            var fileLinesCache = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);

            foreach (var filePath in group.Files)
            {
                string sourceText;
                try
                {
                    sourceText = await File.ReadAllTextAsync(filePath, cancellationToken);
                }
                catch
                {
                    continue;
                }

                var lines = sourceText.Replace("\r\n", "\n").Split('\n');
                fileLinesCache[filePath] = lines;
                Interlocked.Add(ref totalLines, lines.Length);

                var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
                var tree = CSharpSyntaxTree.ParseText(sourceText, parseOptions, path: filePath, cancellationToken: cancellationToken);
                trees.Add(tree);
            }

            if (trees.Count == 0)
                continue;

            var nullableOption = ResolveNullableContext(options.NullableMode, group.ProjectFilePath, rootPath);
            var compilationOptions = new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: nullableOption,
                concurrentBuild: true);

            var compilation = CSharpCompilation.Create(
                assemblyName: $"PrReview_{Guid.NewGuid():N}",
                syntaxTrees: trees,
                references: PlatformReferences.Value,
                options: compilationOptions);

            // 1. Run custom Roslyn DiagnosticAnalyzers
            var compilationWithAnalyzers = compilation.WithAnalyzers(
                analyzers,
                new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty));

            var analyzerDiagnostics = await compilationWithAnalyzers.GetAnalyzerDiagnosticsAsync(cancellationToken);

            foreach (var diag in analyzerDiagnostics)
            {
                TryAddFinding(diag, isCompilerNullable: false, rootPath, diffMap, options, fileLinesCache, findings);
            }

            // 2. Collect Roslyn compiler nullable warnings (CS8600/CS8602/CS8603/CS8604/CS8618/CS8625)
            if (options.NullableMode != NullableAnalysisMode.Off)
            {
                var compilerDiagnostics = compilation.GetDiagnostics(cancellationToken);
                foreach (var diag in compilerDiagnostics)
                {
                    if (RuleCatalog.TrackedRoslynNullableIds.Contains(diag.Id))
                    {
                        TryAddFinding(diag, isCompilerNullable: true, rootPath, diffMap, options, fileLinesCache, findings);
                    }
                }
            }
        }

        sw.Stop();

        var orderedFindings = findings
            .DistinctBy(f => (f.RuleId, f.RelativePath, f.StartLine, f.StartColumn))
            .OrderByDescending(f => f.Severity)
            .ThenBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.StartLine)
            .ThenBy(f => f.StartColumn)
            .ToList();

        return new ReviewReport
        {
            RootPath = rootPath,
            Findings = orderedFindings,
            FilesDiscovered = discoveredFiles.Count,
            FilesAnalyzed = filesToAnalyze.Count,
            ProjectsGrouped = projectGroups.Count,
            TotalLinesScanned = totalLines,
            ElapsedMilliseconds = sw.ElapsedMilliseconds,
            DiffMode = diffMode,
            ChangedFilesInDiff = diffMap?.Count(kv => kv.Value.Count > 0) ?? 0,
            ChangedLinesInDiff = diffMap?.Sum(kv => kv.Value.Count) ?? 0
        };
    }

    public async Task<ReviewReport> AnalyzeSourceSnippetAsync(
        string sourceCode,
        string virtualFilePath = "Snippet.cs",
        NullableAnalysisMode nullableMode = NullableAnalysisMode.Auto,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
        var tree = CSharpSyntaxTree.ParseText(sourceCode, parseOptions, path: virtualFilePath, cancellationToken: cancellationToken);

        var nullableOption = nullableMode == NullableAnalysisMode.Enable
            ? NullableContextOptions.Enable
            : NullableContextOptions.Disable;

        var compilation = CSharpCompilation.Create(
            assemblyName: $"Snippet_{Guid.NewGuid():N}",
            syntaxTrees: [tree],
            references: PlatformReferences.Value,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: nullableOption));

        var analyzers = RuleCatalog.CreateAllAnalyzers();
        var withAnalyzers = compilation.WithAnalyzers(analyzers);

        var fileLinesCache = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            [virtualFilePath] = sourceCode.Replace("\r\n", "\n").Split('\n')
        };

        var options = new AnalysisOptions { NullableMode = nullableMode };
        var findings = new ConcurrentBag<ReviewFinding>();

        foreach (var diag in await withAnalyzers.GetAnalyzerDiagnosticsAsync(cancellationToken))
            TryAddFinding(diag, false, string.Empty, null, options, fileLinesCache, findings);

        if (nullableMode != NullableAnalysisMode.Off)
        {
            foreach (var diag in compilation.GetDiagnostics(cancellationToken))
            {
                if (RuleCatalog.TrackedRoslynNullableIds.Contains(diag.Id))
                    TryAddFinding(diag, true, string.Empty, null, options, fileLinesCache, findings);
            }
        }

        sw.Stop();

        var ordered = findings
            .DistinctBy(f => (f.RuleId, f.RelativePath, f.StartLine, f.StartColumn))
            .OrderBy(f => f.StartLine)
            .ThenBy(f => f.RuleId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new ReviewReport
        {
            RootPath = string.Empty,
            Findings = ordered,
            FilesDiscovered = 1,
            FilesAnalyzed = 1,
            ProjectsGrouped = 1,
            TotalLinesScanned = fileLinesCache[virtualFilePath].Length,
            ElapsedMilliseconds = sw.ElapsedMilliseconds,
            DiffMode = false
        };
    }

    private static void TryAddFinding(
        Diagnostic diag,
        bool isCompilerNullable,
        string rootPath,
        Dictionary<string, HashSet<int>>? diffMap,
        AnalysisOptions options,
        Dictionary<string, string[]> fileLinesCache,
        ConcurrentBag<ReviewFinding> findings)
    {
        if (options.DisabledRules.Contains(diag.Id))
            return;

        if (!diag.Location.IsInSource)
            return;

        var lineSpan = diag.Location.GetLineSpan();
        var filePath = lineSpan.Path;
        if (string.IsNullOrWhiteSpace(filePath))
            return;

        var relativePath = string.IsNullOrEmpty(rootPath)
            ? filePath.Replace('\\', '/')
            : ToNormalizedRelativePath(rootPath, filePath);

        var startLine = lineSpan.StartLinePosition.Line + 1;
        var startCol = lineSpan.StartLinePosition.Character + 1;
        var endLine = lineSpan.EndLinePosition.Line + 1;
        var endCol = lineSpan.EndLinePosition.Character + 1;

        if (diffMap is not null)
        {
            if (!diffMap.TryGetValue(relativePath, out var changedLines))
                return;

            var overlaps = false;
            for (var line = startLine; line <= endLine; line++)
            {
                if (changedLines.Contains(line))
                {
                    overlaps = true;
                    break;
                }
            }
            if (!overlaps)
                return;
        }

        var snippet = ExtractSnippet(fileLinesCache, filePath, startLine);
        RuleCatalog.Metadata.TryGetValue(diag.Id, out var meta);

        var severity = diag.Severity switch
        {
            DiagnosticSeverity.Error => ReviewSeverity.Error,
            DiagnosticSeverity.Warning => ReviewSeverity.Warning,
            _ => ReviewSeverity.Note
        };

        var fingerprint = ComputeFingerprint(diag.Id, relativePath, snippet);

        findings.Add(new ReviewFinding(
            RuleId: diag.Id,
            RuleTitle: meta?.Title ?? diag.Descriptor.Title.ToString(),
            Category: meta?.Category ?? diag.Descriptor.Category,
            Severity: severity,
            Message: diag.GetMessage(),
            Recommendation: meta?.Remediation ?? "Review this diagnostic and address the underlying issue.",
            HelpUri: meta?.HelpUri ?? diag.Descriptor.HelpLinkUri ?? string.Empty,
            FilePath: filePath,
            RelativePath: relativePath,
            StartLine: startLine,
            StartColumn: startCol,
            EndLine: endLine,
            EndColumn: endCol,
            CodeSnippet: snippet,
            Fingerprint: fingerprint,
            IsCompilerNullableDiagnostic: isCompilerNullable));
    }

    private static NullableContextOptions ResolveNullableContext(
        NullableAnalysisMode mode,
        string? projectFilePath,
        string rootPath)
    {
        if (mode == NullableAnalysisMode.Enable)
            return NullableContextOptions.Enable;

        if (mode == NullableAnalysisMode.Off)
            return NullableContextOptions.Disable;

        // Auto mode: check nearest .csproj and Directory.Build.props for <Nullable>enable</Nullable>
        if (projectFilePath is not null && FileHasNullableEnable(projectFilePath))
            return NullableContextOptions.Enable;

        var currentDir = projectFilePath is not null
            ? Path.GetDirectoryName(projectFilePath)
            : rootPath;

        while (!string.IsNullOrEmpty(currentDir))
        {
            var propsPath = Path.Combine(currentDir, "Directory.Build.props");
            if (File.Exists(propsPath) && FileHasNullableEnable(propsPath))
                return NullableContextOptions.Enable;

            if (string.Equals(Path.GetFullPath(currentDir), Path.GetFullPath(rootPath), StringComparison.OrdinalIgnoreCase))
                break;

            currentDir = Path.GetDirectoryName(currentDir);
        }

        return NullableContextOptions.Disable;
    }

    private static bool FileHasNullableEnable(string path)
    {
        try
        {
            var content = File.ReadAllText(path);
            return NullableEnableTagRegex().IsMatch(content);
        }
        catch
        {
            return false;
        }
    }

    private static List<string> DiscoverCSharpFiles(string rootPath, AnalysisOptions options)
    {
        var files = new List<string>();
        var stack = new Stack<string>();
        stack.Push(rootPath);

        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(dir);
            }
            catch
            {
                continue;
            }

            foreach (var subDir in subDirs)
            {
                var name = Path.GetFileName(subDir);
                if (ExcludedDirectories.Contains(name))
                    continue;
                if (!options.IncludeTestFiles && IsLikelyTestDirectory(name))
                    continue;
                stack.Push(subDir);
            }

            IEnumerable<string> csFiles;
            try
            {
                csFiles = Directory.EnumerateFiles(dir, "*.cs");
            }
            catch
            {
                continue;
            }

            foreach (var file in csFiles)
            {
                var fileName = Path.GetFileName(file);
                if (GeneratedFileSuffixes.Any(s => fileName.EndsWith(s, StringComparison.OrdinalIgnoreCase)))
                    continue;

                var rel = ToNormalizedRelativePath(rootPath, file);
                if (options.ExcludeSubstrings.Any(ex => rel.Contains(ex, StringComparison.OrdinalIgnoreCase)))
                    continue;

                files.Add(file);
            }
        }

        files.Sort(StringComparer.OrdinalIgnoreCase);
        return files;
    }

    private static bool IsLikelyTestDirectory(string dirName) =>
        dirName.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase) ||
        dirName.EndsWith(".Test", StringComparison.OrdinalIgnoreCase) ||
        dirName.Equals("tests", StringComparison.OrdinalIgnoreCase) ||
        dirName.Equals("test", StringComparison.OrdinalIgnoreCase);

    private sealed record ProjectFileGroup(string? ProjectFilePath, List<string> Files);

    private static List<ProjectFileGroup> GroupFilesByNearestProject(string rootPath, List<string> files)
    {
        var fullRoot = Path.GetFullPath(rootPath);
        var groups = new Dictionary<string, ProjectFileGroup>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            var csproj = FindNearestCsproj(Path.GetDirectoryName(file)!, fullRoot);
            var key = csproj ?? "__root__";
            if (!groups.TryGetValue(key, out var group))
            {
                group = new ProjectFileGroup(csproj, []);
                groups[key] = group;
            }
            group.Files.Add(file);
        }

        return groups.Values.ToList();
    }

    private static string? FindNearestCsproj(string startDir, string stopRoot)
    {
        var dir = Path.GetFullPath(startDir);
        while (!string.IsNullOrEmpty(dir))
        {
            try
            {
                var csproj = Directory.EnumerateFiles(dir, "*.csproj").FirstOrDefault();
                if (csproj is not null)
                    return csproj;
            }
            catch
            {
                return null;
            }

            if (string.Equals(dir, stopRoot, StringComparison.OrdinalIgnoreCase))
                break;

            var parent = Path.GetDirectoryName(dir);
            if (parent is null || string.Equals(parent, dir, StringComparison.OrdinalIgnoreCase))
                break;
            dir = parent;
        }
        return null;
    }

    private static string ToNormalizedRelativePath(string rootPath, string fullPath) =>
        Path.GetRelativePath(rootPath, fullPath).Replace('\\', '/');

    private static string ExtractSnippet(Dictionary<string, string[]> cache, string filePath, int lineNumber)
    {
        if (!cache.TryGetValue(filePath, out var lines))
            return string.Empty;

        var idx = lineNumber - 1;
        if (idx < 0 || idx >= lines.Length)
            return string.Empty;

        return lines[idx].Trim();
    }

    private static string ComputeFingerprint(string ruleId, string relativePath, string snippet)
    {
        var payload = $"{ruleId}|{relativePath}|{snippet.Trim()}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    private static ImmutableArray<MetadataReference> LoadPlatformReferences()
    {
        var refs = new List<MetadataReference>();
        var tpa = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        if (!string.IsNullOrWhiteSpace(tpa))
        {
            foreach (var assemblyPath in tpa.Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
                    continue;

                var fileName = Path.GetFileName(assemblyPath);
                if (fileName.StartsWith("System.", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Equals("mscorlib.dll", StringComparison.OrdinalIgnoreCase) ||
                    fileName.Equals("netstandard.dll", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        refs.Add(MetadataReference.CreateFromFile(assemblyPath));
                    }
                    catch
                    {
                        // Skip native or unreadable images
                    }
                }
            }
        }

        if (refs.Count == 0)
        {
            refs.Add(MetadataReference.CreateFromFile(typeof(object).Assembly.Location));
            refs.Add(MetadataReference.CreateFromFile(typeof(HttpClient).Assembly.Location));
            refs.Add(MetadataReference.CreateFromFile(typeof(Task).Assembly.Location));
        }

        return refs.ToImmutableArray();
    }
}
