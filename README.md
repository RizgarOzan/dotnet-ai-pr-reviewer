# dotnet-ai-pr-reviewer

[![CI](https://github.com/RizgarOzan/dotnet-ai-pr-reviewer/actions/workflows/ci.yml/badge.svg)](https://github.com/RizgarOzan/dotnet-ai-pr-reviewer/actions/workflows/ci.yml)

A .NET 8 command-line tool and GitHub Action that runs eight custom Roslyn analyzers, plus the compiler's nullable warnings, over the C# lines changed in a pull request and writes SARIF 2.1.0, Markdown and JSON reports.

A full scan of four open-source repositories (Dapper, Polly, Serilog, eShop; 120,882 lines of C#) reported 62 findings; the per-repo table is in the [details](docs/DETAILS.md#measured-on-open-source-c-repositories).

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

## Limitations

- NuGet packages are not resolved. To avoid `dotnet restore`, compilations reference .NET 8 BCL assemblies rather than restoring third-party NuGet packages. BCL types (`Task`, `HttpClient`, `Stream`, `IDisposable`, `Nullable<T>`, `string`) resolve semantically; third-party types implementing `IDisposable` rely on syntax heuristics if not declared in the scanned project.
- Analysis is per method. `DPR003` (`IDisposable`) and `DPR004` (`Nullable<T>.Value`) perform syntax/semantic analysis within the enclosing method rather than full interprocedural dataflow analysis.
- UI framework overrides: Frameworks such as .NET MAUI define `protected virtual void OnAppearing()` / `OnStart()` hooks that developers sometimes override as `async void`; these currently trigger `DPR001` unless suppressed via `--disable-rule DPR001` or refactored.

## Author

Rızgar Ozan, Hacettepe University (BÖTE, 2027), Ankara  
GitHub: [@RizgarOzan](https://github.com/RizgarOzan)

## More

Architecture, design notes, full measurements and everything else: **[docs/DETAILS.md](docs/DETAILS.md)**.
