using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace DotnetAiPrReviewer.Analyzers;

public sealed record RuleMetadata(
    string Id,
    string Title,
    string Category,
    DiagnosticSeverity DefaultSeverity,
    string ShortDescription,
    string Remediation,
    string HelpUri,
    string[] Tags);

public static class RuleCatalog
{
    private const string DocsBaseUrl = "https://github.com/RizgarOzan/dotnet-ai-pr-reviewer/blob/main/docs/RULES.md#";

    public static readonly DiagnosticDescriptor AsyncVoid = new(
        id: "DPR001",
        title: "Avoid async void methods",
        messageFormat: "Method '{0}' is declared 'async void'. Unhandled exceptions will crash the process and callers cannot await completion.",
        category: "Reliability",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Async void methods cannot be awaited and propagate unhandled exceptions directly to the SynchronizationContext or ThreadPool, crashing the host process.",
        helpLinkUri: $"{DocsBaseUrl}dpr001");

    public static readonly DiagnosticDescriptor HttpClientInstantiation = new(
        id: "DPR002",
        title: "Avoid direct HttpClient instantiation",
        messageFormat: "Direct 'new HttpClient()' instantiation ({0}) risks socket exhaustion and stale DNS entries. Use IHttpClientFactory or a shared HttpClient with PooledConnectionLifetime.",
        category: "Reliability",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Creating and disposing HttpClient per request leaves sockets in TIME_WAIT state, exhausting ephemeral ports under load.",
        helpLinkUri: $"{DocsBaseUrl}dpr002");

    public static readonly DiagnosticDescriptor UndisposedResource = new(
        id: "DPR003",
        title: "Dispose IDisposable local resource",
        messageFormat: "Local '{0}' of disposable type '{1}' is not disposed on this path. Use a 'using' declaration/statement or call Dispose().",
        category: "ResourceManagement",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Failing to dispose IDisposable or IAsyncDisposable objects leaks unmanaged handles, file locks, sockets, or database connections.",
        helpLinkUri: $"{DocsBaseUrl}dpr003");

    public static readonly DiagnosticDescriptor NullSafetyHazard = new(
        id: "DPR004",
        title: "Unsafe null handling",
        messageFormat: "{0}",
        category: "NullSafety",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Accessing Nullable<T>.Value without checking HasValue or suppressing nullability on fallible expressions (*OrDefault()!, (x as T)!) can throw InvalidOperationException or NullReferenceException at runtime.",
        helpLinkUri: $"{DocsBaseUrl}dpr004");

    public static readonly DiagnosticDescriptor SyncOverAsync = new(
        id: "DPR005",
        title: "Avoid blocking on async tasks",
        messageFormat: "Blocking call '{0}' on an asynchronous task risks deadlocks and thread-pool starvation. Use 'await' instead.",
        category: "Reliability",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Calling .Result, .Wait(), or .GetAwaiter().GetResult() on a Task or ValueTask blocks the calling thread and can deadlock when a SynchronizationContext is present.",
        helpLinkUri: $"{DocsBaseUrl}dpr005");

    public static readonly DiagnosticDescriptor EmptyCatchBlock = new(
        id: "DPR006",
        title: "Avoid empty catch blocks",
        messageFormat: "Empty catch block ({0}) silently swallows exceptions. Log, handle explicitly, rethrow, or document why ignoring is safe.",
        category: "Reliability",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Empty catch blocks hide runtime failures and make production incidents difficult to diagnose.",
        helpLinkUri: $"{DocsBaseUrl}dpr006");

    public static readonly DiagnosticDescriptor SqlInjectionRisk = new(
        id: "DPR007",
        title: "Potential SQL injection via dynamic string construction",
        messageFormat: "SQL command text in '{0}' is built via string interpolation or concatenation. Use parameterized queries instead.",
        category: "Security",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        description: "Constructing SQL queries via string interpolation or concatenation allows untrusted input to alter query structure.",
        helpLinkUri: $"{DocsBaseUrl}dpr007");

    public static readonly DiagnosticDescriptor StringConcatInLoop = new(
        id: "DPR008",
        title: "Avoid string concatenation inside loops",
        messageFormat: "String variable '{0}' is concatenated inside a loop, causing O(n^2) allocations. Use StringBuilder or string.Join instead.",
        category: "Performance",
        defaultSeverity: DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "Strings are immutable in .NET; concatenating a string in a loop allocates a new string on every iteration.",
        helpLinkUri: $"{DocsBaseUrl}dpr008");

    public static readonly ImmutableDictionary<string, RuleMetadata> Metadata = new Dictionary<string, RuleMetadata>(StringComparer.OrdinalIgnoreCase)
    {
        ["DPR001"] = new(
            "DPR001",
            "Avoid async void methods",
            "Reliability",
            DiagnosticSeverity.Error,
            "Async void methods cannot be awaited and crash the process on unhandled exceptions.",
            "Change the return type from 'async void' to 'async Task' (unless implementing a UI event handler signature).",
            $"{DocsBaseUrl}dpr001",
            ["async", "reliability", "correctness"]),
        ["DPR002"] = new(
            "DPR002",
            "Avoid direct HttpClient instantiation",
            "Reliability",
            DiagnosticSeverity.Warning,
            "Direct 'new HttpClient()' instantiation can exhaust sockets or hold stale DNS entries.",
            "Inject IHttpClientFactory (via AddHttpClient) or reuse a static HttpClient configured with SocketsHttpHandler.PooledConnectionLifetime.",
            $"{DocsBaseUrl}dpr002",
            ["networking", "httpclient", "performance", "reliability"]),
        ["DPR003"] = new(
            "DPR003",
            "Dispose IDisposable local resource",
            "ResourceManagement",
            DiagnosticSeverity.Warning,
            "IDisposable / IAsyncDisposable locals should be deterministically disposed.",
            "Declare the variable with 'using var' (or 'await using var' for IAsyncDisposable), wrap it in a 'using' block, or transfer ownership explicitly.",
            $"{DocsBaseUrl}dpr003",
            ["idisposable", "memory", "resources"]),
        ["DPR004"] = new(
            "DPR004",
            "Unsafe null handling",
            "NullSafety",
            DiagnosticSeverity.Warning,
            "Unchecked Nullable<T>.Value access or null-forgiving '!' on fallible calls can throw at runtime.",
            "Check 'HasValue' / 'is not null', use pattern matching ('if (x is { } value)'), or handle the null branch explicitly instead of suppressing with '!'.",
            $"{DocsBaseUrl}dpr004",
            ["nullability", "correctness"]),
        ["DPR005"] = new(
            "DPR005",
            "Avoid blocking on async tasks",
            "Reliability",
            DiagnosticSeverity.Warning,
            "Sync-over-async calls (.Result, .Wait(), .GetAwaiter().GetResult()) risk deadlocks and thread-pool starvation.",
            "Make the enclosing method async and 'await' the task instead of blocking synchronously.",
            $"{DocsBaseUrl}dpr005",
            ["async", "deadlock", "performance"]),
        ["DPR006"] = new(
            "DPR006",
            "Avoid empty catch blocks",
            "Reliability",
            DiagnosticSeverity.Warning,
            "Empty catch blocks silently swallow exceptions.",
            "Log the exception, catch only the expected exception type with recovery logic, rethrow with 'throw;', or add an explanatory comment if ignoring is deliberate.",
            $"{DocsBaseUrl}dpr006",
            ["exceptions", "maintainability"]),
        ["DPR007"] = new(
            "DPR007",
            "Potential SQL injection via dynamic string construction",
            "Security",
            DiagnosticSeverity.Error,
            "Interpolated or concatenated SQL strings can expose the application to SQL injection.",
            "Use parameterized queries (DbParameter / SqlParameter, Dapper anonymous parameters, or EF Core FromSqlInterpolated).",
            $"{DocsBaseUrl}dpr007",
            ["security", "sql-injection", "owasp"]),
        ["DPR008"] = new(
            "DPR008",
            "Avoid string concatenation inside loops",
            "Performance",
            DiagnosticSeverity.Warning,
            "Repeated '+=' on a string inside a loop allocates O(n^2) memory.",
            "Accumulate fragments in a System.Text.StringBuilder and call ToString() once after the loop, or use string.Join / string.Create.",
            $"{DocsBaseUrl}dpr008",
            ["performance", "allocations"]),
        ["CS8600"] = new(
            "CS8600",
            "Converting null literal or possible null value to non-nullable type",
            "NullSafety",
            DiagnosticSeverity.Warning,
            "Roslyn nullable flow analysis detected a possible null assignment to a non-nullable reference type.",
            "Guard against null before assignment, provide a fallback with '??', or annotate the target type as nullable.",
            "https://learn.microsoft.com/dotnet/csharp/language-reference/compiler-messages/nullable-warnings",
            ["nullability", "roslyn-compiler"]),
        ["CS8602"] = new(
            "CS8602",
            "Dereference of a possibly null reference",
            "NullSafety",
            DiagnosticSeverity.Warning,
            "Roslyn nullable flow analysis detected dereferencing a reference that may be null.",
            "Add a null check ('if (x is not null)'), use null-conditional access ('?.'), or ensure the value is initialized.",
            "https://learn.microsoft.com/dotnet/csharp/language-reference/compiler-messages/nullable-warnings",
            ["nullability", "roslyn-compiler"]),
        ["CS8603"] = new(
            "CS8603",
            "Possible null reference return",
            "NullSafety",
            DiagnosticSeverity.Warning,
            "Roslyn nullable flow analysis detected a possible null return from a non-nullable return signature.",
            "Return a non-null fallback value or change the method's return type to nullable ('T?').",
            "https://learn.microsoft.com/dotnet/csharp/language-reference/compiler-messages/nullable-warnings",
            ["nullability", "roslyn-compiler"]),
        ["CS8604"] = new(
            "CS8604",
            "Possible null reference argument",
            "NullSafety",
            DiagnosticSeverity.Warning,
            "Roslyn nullable flow analysis detected passing a possibly null value to a non-nullable parameter.",
            "Validate the argument for null before calling (e.g. ArgumentNullException.ThrowIfNull) or accept a nullable parameter.",
            "https://learn.microsoft.com/dotnet/csharp/language-reference/compiler-messages/nullable-warnings",
            ["nullability", "roslyn-compiler"]),
        ["CS8618"] = new(
            "CS8618",
            "Non-nullable field or property uninitialized",
            "NullSafety",
            DiagnosticSeverity.Warning,
            "Roslyn nullable flow analysis detected a non-nullable field or property not initialized when exiting constructor.",
            "Initialize the member in the constructor, use the 'required' modifier, provide a default value, or mark it nullable.",
            "https://learn.microsoft.com/dotnet/csharp/language-reference/compiler-messages/nullable-warnings",
            ["nullability", "roslyn-compiler"]),
        ["CS8625"] = new(
            "CS8625",
            "Cannot convert null literal to non-nullable reference type",
            "NullSafety",
            DiagnosticSeverity.Warning,
            "Roslyn nullable flow analysis detected converting a null literal to a non-nullable type.",
            "Provide a non-null value or declare the variable/parameter as nullable.",
            "https://learn.microsoft.com/dotnet/csharp/language-reference/compiler-messages/nullable-warnings",
            ["nullability", "roslyn-compiler"]),
    }.ToImmutableDictionary(StringComparer.OrdinalIgnoreCase);

    public static readonly ImmutableHashSet<string> TrackedRoslynNullableIds = ImmutableHashSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "CS8600", "CS8602", "CS8603", "CS8604", "CS8618", "CS8625");

    public static ImmutableArray<DiagnosticAnalyzer> CreateAllAnalyzers() =>
        ImmutableArray.Create<DiagnosticAnalyzer>(
            new AsyncVoidAnalyzer(),
            new HttpClientInstantiationAnalyzer(),
            new UndisposedResourceAnalyzer(),
            new NullSafetyAnalyzer(),
            new SyncOverAsyncAnalyzer(),
            new EmptyCatchBlockAnalyzer(),
            new SqlInjectionRiskAnalyzer(),
            new StringConcatInLoopAnalyzer());
}
