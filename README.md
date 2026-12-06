# dotnet-ai-pr-reviewer

[![CI](https://github.com/RizgarOzan/dotnet-ai-pr-reviewer/actions/workflows/ci.yml/badge.svg)](https://github.com/RizgarOzan/dotnet-ai-pr-reviewer/actions/workflows/ci.yml)

A .NET 8 command-line tool and GitHub Action that runs eight custom Roslyn analyzers, plus the compiler's nullable warnings, over the C# lines changed in a pull request and writes SARIF 2.1.0, Markdown and JSON reports.

A full scan of four open-source repositories (Dapper, Polly, Serilog, eShop; 120,882 lines of C#) reported 62 findings; the per-repo table is [below](#measured-on-open-source-c-repositories).

```bash
dotnet run --configuration Release --project src/DotnetAiPrReviewer.Cli -- --path samples --diff samples/sample-pr.patch
```

Despite the name, there is no LLM in it. It works offline, needs no API key, and doesn't run
`dotnet restore` on the scanned code.

## Problem

Some runtime bugs in .NET services compile without warnings and are easy to miss in review:

- `async void` methods: an escaping exception crashes the process.
- `new HttpClient()` per request (often in a `using` block), which can exhaust sockets.
- Undisposed `IDisposable`/`IAsyncDisposable` locals (`FileStream`, `DbDataReader`, `CancellationTokenSource`, `JsonDocument`, `HttpRequestMessage`).
- Unchecked `Nullable<T>.Value`, null-forgiving operators on values that can be null (`FirstOrDefault()!`, `(x as T)!`), and nullable reference warnings (`CS8600`–`CS8625`).
- Sync-over-async blocking (`.Result`, `.Wait()`, `.GetAwaiter().GetResult()`), which can starve the thread pool or deadlock.
- Empty `catch` blocks, SQL built with string interpolation or concatenation, and string `+=` inside loops ($O(n^2)$).

Turning on extra analyzer packages for a whole legacy solution tends to produce a lot of noise.
This tool reports only findings on lines a PR adds or changes (or scans a whole directory on
request), and gives each finding a stable fingerprint so GitHub can show it inline on the PR.

## How it works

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

### Rules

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


## Measured on open-source C# repositories

Full scans (`--no-tests --nullable-mode auto`) of clones at the listed commits on Linux x64, .NET SDK 8.0.428, Release build. Re-running all four on 2026-12-06 gave identical file, LOC and finding counts; times were within 13% of the ones below.

| Repository | Commit | C# files | Project groups | LOC scanned | Time | Findings | By rule |
|---|---|---:|---:|---:|---:|---:|---|
| [`DapperLib/Dapper`](https://github.com/DapperLib/Dapper) | `b5e17f9` | 102 | 6 | 16,115 | 3,497 ms | 17 (4 err, 13 warn) | `DPR003=5, DPR005=4, DPR006=4, DPR007=4` |
| [`App-vNext/Polly`](https://github.com/App-vNext/Polly) | `4384160` | 478 | 15 | 42,587 | 5,068 ms | 9 (0 err, 9 warn) | `DPR002=5, DPR003=2, CS8603=1, DPR004=1` |
| [`serilog/serilog`](https://github.com/serilog/serilog) | `271a44a` | 444 | 35 | 41,335 | 4,476 ms | 13 (0 err, 13 warn) | `DPR008=6, CS8602=1, CS8603=1, CS8604=1, DPR003=1, DPR004=1, DPR005=1, DPR006=1` |
| [`dotnet/eShop`](https://github.com/dotnet/eShop) | `f75cb1d` | 486 | 20 | 20,845 | 2,919 ms | 23 (7 err, 16 warn) | `DPR006=10, DPR001=7, DPR003=3, DPR002=2, DPR004=1` |
| Total | | 1,510 | 76 | 120,882 | 15,960 ms | 62 | |

### Notes from reading the findings

- Dapper: 10 of the 17 findings are in the benchmark comparators under
  `benchmarks/Dapper.Tests.Performance/` (Massive, PetaPoco, `LegacyTests.cs`, `Program.cs`).
  The other 7 are 3 `DPR005` in the core library (`Dapper/Extensions.cs`, `Dapper/SqlMapper.cs`)
  and 4 `DPR006` in `Dapper.ProviderTools/`; these were not triaged further.
- Serilog: `DPR008` flags string `+=` inside a character loop in
  `src/Serilog.Expressions/Expressions/Compilation/Text/LikeSyntaxTransformer.cs` (lines 80–111).
  `RequestLoggingMiddleware.cs:66` uses the empty `catch (Exception ex) when (LogCompletion(...)) { }`
  idiom on purpose; reading it led to the `when (...)` exemption in `DPR006` and a regression test.
- Polly: two `DPR004` false positives found in earlier runs (`if (maxDelay is TimeSpan maxDelayValue)`
  in `RetryHelper.cs` and `_correlationId ??= Guid.NewGuid()` in `Context.cs`) led to pattern-match
  and `??=` guards in the null-safety analyzer, with unit tests.
- eShop: all 7 `DPR001` findings are in the .NET MAUI client (`src/ClientApp/`). Six are
  `async void` overrides of framework methods (`OnStart`, `OnAppearing`, `OnPropertyChanged`,
  `OnHandlerChanged`, `ApplyQueryAttributes`, `Invoke`) whose base signature returns `void`;
  the seventh is a static `OnCheckedChanged` property-changed callback.

### Sample PR-diff run

Against the included [`samples/`](samples/) directory:

```bash
dotnet run --configuration Release --project src/DotnetAiPrReviewer.Cli/DotnetAiPrReviewer.Cli.csproj -- \
  --path samples \
  --diff samples/sample-pr.patch \
  --sarif samples/sample-report.sarif \
  --markdown samples/sample-report.md
```

Output. The pre-existing empty catch in `LegacySwallow()` is outside the diff, so it is not reported:

```text
dotnet-ai-pr-reviewer v1.0.0 (Roslyn C# Analyzer)
Target   : ./samples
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

The generated reports are in [`samples/sample-report.sarif`](samples/sample-report.sarif) and [`samples/sample-report.md`](samples/sample-report.md).


## Quick start

### Prerequisites
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

### Build and test

```bash
dotnet build --configuration Release
dotnet test --configuration Release --no-build
```

Output:
```text
Passed!  - Failed:     0, Passed:    20, Skipped:     0, Total:    20, Duration: 1 s - DotnetAiPrReviewer.Tests.dll (net8.0)
```

### CLI usage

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

### GitHub Action with code scanning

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


## Project layout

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

## Limitations

- NuGet packages are not resolved. To avoid `dotnet restore`, compilations reference .NET 8 BCL assemblies rather than restoring third-party NuGet packages. BCL types (`Task`, `HttpClient`, `Stream`, `IDisposable`, `Nullable<T>`, `string`) resolve semantically; third-party types implementing `IDisposable` rely on syntax heuristics if not declared in the scanned project.
- Analysis is per method. `DPR003` (`IDisposable`) and `DPR004` (`Nullable<T>.Value`) perform syntax/semantic analysis within the enclosing method rather than full interprocedural dataflow analysis.
- UI framework overrides: Frameworks such as .NET MAUI define `protected virtual void OnAppearing()` / `OnStart()` hooks that developers sometimes override as `async void`; these currently trigger `DPR001` unless suppressed via `--disable-rule DPR001` or refactored.


## Author

Rızgar Ozan, Hacettepe University (BÖTE, 2027), Ankara  
GitHub: [@RizgarOzan](https://github.com/RizgarOzan)
