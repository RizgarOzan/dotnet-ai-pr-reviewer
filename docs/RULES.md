# Analyzer Rules Reference

`dotnet-ai-pr-reviewer` ships **8 custom Roslyn `DiagnosticAnalyzer` rules (`DPR001`–`DPR008`)** plus integration with **Roslyn's built-in nullable flow-analysis compiler diagnostics (`CS8600`, `CS8602`, `CS8603`, `CS8604`, `CS8618`, `CS8625`)**.

## Custom Roslyn Analyzers

| Rule ID | Title | Category | Severity |
|---|---|---|---|
| `DPR001` | Avoid `async void` methods | Reliability | Error |
| `DPR002` | Avoid direct `HttpClient` instantiation | Reliability | Warning |
| `DPR003` | Dispose `IDisposable` local resource | ResourceManagement | Warning |
| `DPR004` | Unsafe null handling | NullSafety | Warning |
| `DPR005` | Avoid blocking on async tasks | Reliability | Warning |
| `DPR006` | Avoid empty `catch` blocks | Reliability | Warning |
| `DPR007` | Potential SQL injection via dynamic string construction | Security | Error |
| `DPR008` | Avoid string concatenation inside loops | Performance | Warning |

---

### DPR001
**Avoid `async void` methods**
- **Why it matters:** Exceptions thrown in `async void` methods cannot be caught by callers and crash the process via the `SynchronizationContext` or `ThreadPool`. Callers also have no `Task` to await completion.
- **False-positive guard:** Standard UI event handlers matching `(object sender, *EventArgs e)` are excluded.
- **Fix:** Return `async Task` instead of `async void`.

### DPR002
**Avoid direct `HttpClient` instantiation**
- **Why it matters:** Instantiating and disposing `HttpClient` per call leaves TCP connections in `TIME_WAIT`, leading to ephemeral port exhaustion under load.
- **False-positive guard:** Intentional `static` field/property singleton initializations are permitted.
- **Fix:** Use `IHttpClientFactory` (DI) or a shared `HttpClient` backed by `SocketsHttpHandler` with `PooledConnectionLifetime`.

### DPR003
**Dispose `IDisposable` local resource**
- **Why it matters:** Local `IDisposable`/`IAsyncDisposable` objects (streams, DB connections/commands, `CancellationTokenSource`, crypto handles, `JsonDocument`, sockets) leak unmanaged OS handles if not deterministically disposed.
- **False-positive guard:** Skips `using var` / `using (...)`, explicit `.Dispose()`/`.DisposeAsync()`/`.Close()`, ownership transfers (returned values, field/property assignments, wrapper constructors like `new StreamReader(stream)`, collection `.Add(...)`), and `Task`/`MemoryStream`/`StringReader`/`StringWriter`.
- **Fix:** Prefer `using var` or `await using var`.

### DPR004
**Unsafe null handling**
- **Why it matters:** Accessing `.Value` on `Nullable<T>` without checking `.HasValue` / `is not null` throws `InvalidOperationException`. Applying the null-forgiving operator `!` directly to `(x as T)!` or fallible lookup methods (`FirstOrDefault()!`, `Find()!`, `GetService()!`) hides runtime `NullReferenceException`s.
- **False-positive guard:** Recognizes `if (x.HasValue)`, `x != null`, `x is not null`, ternary `?:`, short-circuit `&&`/`||`, and early-return guards (`if (!x.HasValue) return;`).
- **Fix:** Use pattern matching (`if (x is { } val)`) or explicit null handling.

### DPR005
**Avoid blocking on async tasks**
- **Why it matters:** `.Result`, `.Wait()`, and `.GetAwaiter().GetResult()` block threads, cause thread-pool starvation under concurrency, and deadlock when a `SynchronizationContext` is present.
- **False-positive guard:** Skips `.Result` guarded by `IsCompleted` / `IsCompletedSuccessfully` fast-path checks.
- **Fix:** Make the enclosing method `async` and `await` the task.

### DPR006
**Avoid empty `catch` blocks**
- **Why it matters:** Empty `catch` blocks silently hide production bugs and state corruption.
- **False-positive guard:** Skips empty catch blocks containing an explanatory comment documenting why ignoring the exception is intentional.
- **Fix:** Log, handle, rethrow (`throw;`), or comment clearly.

### DPR007
**Potential SQL injection via dynamic string construction**
- **Why it matters:** Interpolating (`$"SELECT ... {userInput}"`), concatenating (`+`), or `string.Format`-ing non-constant values into `CommandText`, `new SqlCommand(...)`, `FromSqlRaw(...)`, or `ExecuteSqlRaw(...)` enables SQL injection.
- **False-positive guard:** Compile-time constant string expressions are ignored.
- **Fix:** Use parameterized queries (`SqlParameter`, Dapper parameters, or EF Core `FromSqlInterpolated`).

### DPR008
**Avoid string concatenation inside loops**
- **Why it matters:** Strings are immutable; `+=` on an outer-scope string variable inside `for`/`foreach`/`while`/`do` allocates $O(n^2)$ memory.
- **False-positive guard:** Only flags `System.String` variables declared outside the enclosing loop.
- **Fix:** Use `System.Text.StringBuilder` or `string.Join`.

---

## Roslyn Built-In Nullable Flow Warnings

When `--nullable-mode auto` (default) detects `<Nullable>enable</Nullable>` in a project's `.csproj` / `Directory.Build.props` or `#nullable enable` in source (or when `--nullable-mode enable` is passed), the analyzer also surfaces Roslyn's compiler nullable flow diagnostics:

- `CS8600`: Converting null literal or possible null value to non-nullable type
- `CS8602`: Dereference of a possibly null reference
- `CS8603`: Possible null reference return
- `CS8604`: Possible null reference argument
- `CS8618`: Non-nullable field or property uninitialized when exiting constructor
- `CS8625`: Cannot convert null literal to non-nullable reference type
