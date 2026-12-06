# dotnet-ai-pr-reviewer

A **.NET 8 (C#)** static PR reviewer and GitHub Action powered by **Roslyn (`Microsoft.CodeAnalysis.CSharp`)** custom `DiagnosticAnalyzer` rules and compiler nullable flow analysis. It inspects C# pull request diffs (or full repositories) for high-impact defects—`async void`, `HttpClient` misuse, `IDisposable` leaks, unsafe null handling, sync-over-async deadlocks, empty `catch` blocks, dynamic SQL construction, and quadratic loop string concatenation—and emits **SARIF 2.1.0** (compatible with GitHub Code Scanning), **Markdown PR summaries**, and **JSON** reports.

100% deterministic and offline by default—no paid API keys, no external LLM calls, and no full NuGet restore required to scan a PR diff.

---

## Problem

Code reviews on .NET services repeatedly miss subtle runtime bugs that compile cleanly without warnings or slip past legacy warning baselines:

- `async void` methods that crash the host process when an exception escapes.
- Per-request `new HttpClient()` allocations (especially inside `using` blocks) that exhaust ephemeral ports (`TIME_WAIT`).
- Undisposed `IDisposable`/`IAsyncDisposable` handles (`FileStream`, `DbDataReader`, `CancellationTokenSource`, `JsonDocument`, `HttpRequestMessage`).
- Unchecked `Nullable<T>.Value` dereferences, risky null-forgiving operators (`FirstOrDefault()!`, `(x as T)!`), and nullable reference type warnings (`CS8600`–`CS8625`).
- Sync-over-async blocking (`.Result`, `.Wait()`, `.GetAwaiter().GetResult()`) causing thread-pool starvation and deadlocks.
- Silent `catch` blocks, SQL injection via string interpolation/concatenation, and $O(n^2)$ string concatenation inside loops.

Running a full solution build with heavy analyzer packages in CI is often slow or noisy on legacy codebases. `dotnet-ai-pr-reviewer` scopes Roslyn analysis to **only the added/modified lines in a PR diff** (or scans an entire repo on demand) and outputs standard **SARIF 2.1.0** with stable fingerprints so findings show up inline on GitHub PRs.

---

## How It Works

```text
  git diff / .patch / directory
               │
               ▼
  UnifiedDiffParser ──► changed file -> changed line set
               │
               ▼
  RoslynPrAnalyzer
    ├─ Groups .cs files by nearest .csproj (avoids top-level collisions, reads <Nullable>enable</Nullable>)
    ├─ Builds CSharpCompilation against .NET 8 BCL Trusted Platform Assemblies
    ├─ Runs 8 custom Roslyn DiagnosticAnalyzers (DPR001–DPR008) via CompilationWithAnalyzers
    └─ Surfaces Roslyn compiler nullable flow warnings (CS8600/8602/8603/8604/8618/8625)
               │
               ▼
  Diff-Hunk Filter + Deterministic SHA-256 Fingerprints
               │
       ┌───────┼────────┐
       ▼       ▼        ▼
  SARIF 2.1.0  Markdown  JSON + CLI exit code (--fail-on)
```

### Rules Implemented

See [`docs/RULES.md`](docs/RULES.md) for full details and false-positive guards.

| Rule ID | Category | Severity | Description |
|---|---|---|---|
| `DPR001` | Reliability | Error | Avoid `async void` methods (skips `(object, *EventArgs)` event handlers) |
| `DPR002` | Reliability | Warning | Avoid direct `new HttpClient()` instantiation (allows `static` shared clients) |
| `DPR003` | ResourceManagement | Warning | Dispose local `IDisposable`/`IAsyncDisposable` resources (tracks `using`, `.Dispose()`, return/field/wrapper ownership transfer) |
| `DPR004` | NullSafety | Warning | Unchecked `Nullable<T>.Value` access or risky `!` on `(x as T)!` / `*OrDefault()!` |
| `DPR005` | Reliability | Warning | Sync-over-async blocking (`.Result`, `.Wait()`, `.GetAwaiter().GetResult()`, skips `IsCompleted*` fast paths) |
| `DPR006` | Reliability | Warning | Empty `catch` blocks without an explanatory comment or `when (...)` filter |
| `DPR007` | Security | Error | Dynamic SQL construction via interpolation, `+`, or `string.Format` in `CommandText` / `SqlCommand` / `FromSqlRaw` / `ExecuteSqlRaw` |
| `DPR008` | Performance | Warning | String `+=` concatenation on an outer variable inside loops |
| `CS8600`–`CS8625` | NullSafety | Warning | Roslyn compiler nullable reference flow warnings (`CS8600`, `CS8602`, `CS8603`, `CS8604`, `CS8618`, `CS8625`) |

---

## Measured Results on Real Open-Source C# Repositories

Measured locally on Linux x64 (`.NET SDK 8.0.428`, Release build) against shallow clones of four well-known open-source .NET repositories (`--no-tests`, `--nullable-mode auto`):

| Repository | Commit | C# Files | Project Groups | LOC Scanned | Time | Findings | Breakdown by Rule |
|---|---|---:|---:|---:|---:|---:|---|
| [`DapperLib/Dapper`](https://github.com/DapperLib/Dapper) | `b5e17f9` | 102 | 6 | 16,115 | 3,497 ms | **17** (4 err, 13 warn) | `DPR003=5, DPR005=4, DPR006=4, DPR007=4` |
| [`App-vNext/Polly`](https://github.com/App-vNext/Polly) | `4384160` | 478 | 15 | 42,587 | 5,068 ms | **9** (0 err, 9 warn) | `DPR002=5, DPR003=2, CS8603=1, DPR004=1` |
| [`serilog/serilog`](https://github.com/serilog/serilog) | `271a44a` | 444 | 35 | 41,335 | 4,476 ms | **13** (0 err, 13 warn) | `DPR008=6, CS8602=1, CS8603=1, CS8604=1, DPR003=1, DPR004=1, DPR005=1, DPR006=1` |
| [`dotnet/eShop`](https://github.com/dotnet/eShop) | `f75cb1d` | 486 | 20 | 20,845 | 2,919 ms | **23** (7 err, 16 warn) | `DPR006=10, DPR001=7, DPR003=3, DPR002=2, DPR004=1` |
| **Total** | — | **1,510** | **76** | **120,882** | **15,960 ms** | **62** | **~7,574 LOC/sec** |

### Notes from Manual Inspection of Real Findings
- **Dapper**: Core `Dapper/` had **0 findings**; all 17 findings were in legacy benchmark comparators (`benchmarks/Dapper.Tests.Performance/Massive`, `PetaPoco`, `LegacyTests`).
- **Serilog**: Caught genuine string `+=` inside a character loop in `src/Serilog.Expressions/Expressions/Compilation/Text/LikeSyntaxTransformer.cs:80-111` (`DPR008`). Manual inspection also revealed `RequestLoggingMiddleware.cs:66` used the C# `catch (Exception ex) when (LogCompletion(...)) { }` exception-filter idiom, which led us to add a `catchClause.Filter is not null` guard and regression test.
- **Polly**: Manual inspection of initial runs revealed two `DPR004` false positives (`if (maxDelay is TimeSpan maxDelayValue)` in `RetryHelper.cs` and `_correlationId ??= Guid.NewGuid()` in `Context.cs`); both patterns were added to `NullSafetyAnalyzer`'s guard detection and unit tests, reducing Polly findings from 11 to 9.
- **eShop**: The 7 `DPR001` findings are `.NET MAUI` lifecycle overrides (`protected override async void OnStart()`, `OnAppearing()`, `OnPropertyChanged()`, etc.) in `src/ClientApp/`, which intentionally match the MAUI `void` override signature where `async Task` is not available without refactoring to a fire-and-forget safe wrapper.

### Sample PR-Diff Run (Actual Output)

Reproducible command against the included [`samples/`](samples/) directory:

```bash
dotnet run --configuration Release --project src/DotnetAiPrReviewer.Cli/DotnetAiPrReviewer.Cli.csproj -- \
  --path samples \
  --diff samples/sample-pr.patch \
  --sarif samples/sample-report.sarif \
  --markdown samples/sample-report.md
```

Actual output (note that pre-existing `LegacySwallow()` outside the PR diff is excluded):

```text
dotnet-ai-pr-reviewer v1.0.0 (Roslyn C# Analyzer)
Target   : /workspace/projeler/dotnet-ai-pr-reviewer/samples
Mode     : PR diff (1 files, 21 changed lines)
Scanned  : 1 / 1 C# files (1 project group(s), 44 LOC) in 997 ms
Findings : 7 total (1 errors, 6 warnings, 0 notes)
By Rule  : DPR004=2, DPR001=1, DPR002=1, DPR003=1, DPR005=1, DPR008=1

  [ERROR  ] DPR001 OrderProcessor.cs:24:23
            Method 'ProcessOrder' is declared 'async void'. Unhandled exceptions will crash the process and callers cannot await completion.
            > public async void ProcessOrder(string userId, int? discountCode, string[] items)
  [WARNING] DPR002 OrderProcessor.cs:26:26
            Direct 'new HttpClient()' instantiation (inside a 'using' block/declaration) risks socket exhaustion and stale DNS entries. Use IHttpClientFactory or a shared HttpClient with PooledConnectionLifetime.
            > using var http = new HttpClient();
  [WARNING] DPR005 OrderProcessor.cs:27:87
            Blocking call '.Result' on an asynchronous task risks deadlocks and thread-pool starvation. Use 'await' instead.
            > var response = http.GetStringAsync($"https://api.example.com/users/{userId}").Result;
  [WARNING] DPR003 OrderProcessor.cs:29:13
            Local 'stream' of disposable type 'FileStream' is not disposed on this path. Use a 'using' declaration/statement or call Dispose().
            > var stream = new FileStream("audit.log", FileMode.Append);
  [WARNING] DPR004 OrderProcessor.cs:32:24
            Unchecked access to 'discountCode.Value' on Nullable<int>. Check '.HasValue' or use pattern matching before accessing '.Value'.
            > var discount = discountCode.Value;
  [WARNING] DPR008 OrderProcessor.cs:36:13
            String variable 'summary' is concatenated inside a loop, causing O(n^2) allocations. Use StringBuilder or string.Join instead.
            > summary += item + ",";
  [WARNING] DPR004 OrderProcessor.cs:39:21
            Null-forgiving operator '!' suppresses nullability on 'FirstOrDefault(...)' which returns null when absent. Handle null or use the non-default overload.
            > var first = items.FirstOrDefault()!;
```

See generated artifacts in [`samples/sample-report.sarif`](samples/sample-report.sarif) and [`samples/sample-report.md`](samples/sample-report.md).

---

## Quick Start

### Prerequisites
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

### Build & Run Tests

```bash
dotnet build --configuration Release
dotnet test --configuration Release --no-build
```

Measured test output:
```text
Passed!  - Failed:     0, Passed:    20, Skipped:     0, Total:    20, Duration: 1 s - DotnetAiPrReviewer.Tests.dll (net8.0)
```

### CLI Usage

```bash
# Full scan of a repository
dotnet run --configuration Release --project src/DotnetAiPrReviewer.Cli -- \
  --path /path/to/repo --no-tests --sarif report.sarif --markdown report.md

# Scope findings strictly to a PR git diff
dotnet run --configuration Release --project src/DotnetAiPrReviewer.Cli -- \
  --path /path/to/repo --git-base origin/main --git-head HEAD \
  --sarif pr-review.sarif --fail-on error

# List all supported rules
dotnet run --configuration Release --project src/DotnetAiPrReviewer.Cli -- --rules
```

### Use as a GitHub Action (with GitHub Code Scanning)

```yaml
name: C# PR Review

on:
  pull_request:
    branches: [main]

permissions:
  contents: read
  security-events: write

jobs:
  roslyn-pr-review:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
        with:
          fetch-depth: 0

      - name: Run dotnet-ai-pr-reviewer
        id: review
        uses: RizgarOzan/dotnet-ai-pr-reviewer@main
        with:
          path: "."
          git-base: ${{ github.event.pull_request.base.sha }}
          git-head: ${{ github.sha }}
          sarif-file: pr-review.sarif
          markdown-file: pr-review.md
          fail-on: error

      - name: Upload SARIF to GitHub Code Scanning
        if: always()
        uses: github/codeql-action/upload-sarif@v3
        with:
          sarif_file: ${{ steps.review.outputs.sarif-file }}
```

---

## Project Layout

```text
DotnetAiPrReviewer.sln
├── action.yml                                      # Composite GitHub Action
├── docs/
│   ├── RULES.md                                    # Rule catalog & false-positive guards
│   └── ci-workflow-example.yml                     # Ready-to-copy GitHub Actions CI template
├── samples/                                        # Reproducible PR diff sample + SARIF/MD output
├── src/
│   ├── DotnetAiPrReviewer.Analyzers/               # 8 Roslyn DiagnosticAnalyzers (DPR001–DPR008)
│   ├── DotnetAiPrReviewer.Core/                    # UnifiedDiffParser, RoslynPrAnalyzer, SARIF/MD/JSON writers
│   └── DotnetAiPrReviewer.Cli/                     # dotnet-pr-review CLI runner
└── tests/
    └── DotnetAiPrReviewer.Tests/                   # 20 xUnit unit & end-to-end tests
```

## Known Limitations

- **External NuGet type resolution**: To stay fast and work without `dotnet restore`, compilations reference .NET 8 BCL assemblies rather than restoring third-party NuGet packages. BCL types (`Task`, `HttpClient`, `Stream`, `IDisposable`, `Nullable<T>`, `string`) resolve semantically; third-party types implementing `IDisposable` rely on syntax heuristics if not declared in the scanned project.
- **Intraprocedural control-flow**: `DPR003` (`IDisposable`) and `DPR004` (`Nullable<T>.Value`) perform syntax/semantic analysis within the enclosing method rather than full interprocedural dataflow analysis.
- **UI framework lifecycle overrides**: Frameworks such as .NET MAUI define `protected virtual void OnAppearing()` / `OnStart()` hooks that developers sometimes override as `async void`; these currently trigger `DPR001` unless suppressed via `--disable-rule DPR001` or refactored.

---

## Author

**Rızgar Ozan** — Hacettepe University (BÖTE, 2027), Ankara  
GitHub: [@RizgarOzan](https://github.com/RizgarOzan)
