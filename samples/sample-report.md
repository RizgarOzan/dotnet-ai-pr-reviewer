## dotnet-ai-pr-reviewer Report

- **Mode:** PR diff (1 changed file(s), 21 added/modified line(s))
- **Files analyzed:** 1 / 1 C# files (44 LOC)
- **Duration:** 997 ms
- **Findings:** **7** total (`1` errors, `6` warnings, `0` notes)

### Findings by Rule

| Rule | Count |
|------|------:|
| `DPR004` | 2 |
| `DPR001` | 1 |
| `DPR002` | 1 |
| `DPR003` | 1 |
| `DPR005` | 1 |
| `DPR008` | 1 |

### Detailed Findings

- **[ERROR] `DPR001`** `OrderProcessor.cs:24` — Method 'ProcessOrder' is declared 'async void'. Unhandled exceptions will crash the process and callers cannot await completion.
  ```csharp
  public async void ProcessOrder(string userId, int? discountCode, string[] items)
  ```
  > **Recommendation:** Change the return type from 'async void' to 'async Task' (unless implementing a UI event handler signature).
- **[WARNING] `DPR002`** `OrderProcessor.cs:26` — Direct 'new HttpClient()' instantiation (inside a 'using' block/declaration) risks socket exhaustion and stale DNS entries. Use IHttpClientFactory or a shared HttpClient with PooledConnectionLifetime.
  ```csharp
  using var http = new HttpClient();
  ```
  > **Recommendation:** Inject IHttpClientFactory (via AddHttpClient) or reuse a static HttpClient configured with SocketsHttpHandler.PooledConnectionLifetime.
- **[WARNING] `DPR005`** `OrderProcessor.cs:27` — Blocking call '.Result' on an asynchronous task risks deadlocks and thread-pool starvation. Use 'await' instead.
  ```csharp
  var response = http.GetStringAsync($"https://api.example.com/users/{userId}").Result;
  ```
  > **Recommendation:** Make the enclosing method async and 'await' the task instead of blocking synchronously.
- **[WARNING] `DPR003`** `OrderProcessor.cs:29` — Local 'stream' of disposable type 'FileStream' is not disposed on this path. Use a 'using' declaration/statement or call Dispose().
  ```csharp
  var stream = new FileStream("audit.log", FileMode.Append);
  ```
  > **Recommendation:** Declare the variable with 'using var' (or 'await using var' for IAsyncDisposable), wrap it in a 'using' block, or transfer ownership explicitly.
- **[WARNING] `DPR004`** `OrderProcessor.cs:32` — Unchecked access to 'discountCode.Value' on Nullable<int>. Check '.HasValue' or use pattern matching before accessing '.Value'.
  ```csharp
  var discount = discountCode.Value;
  ```
  > **Recommendation:** Check 'HasValue' / 'is not null', use pattern matching ('if (x is { } value)'), or handle the null branch explicitly instead of suppressing with '!'.
- **[WARNING] `DPR008`** `OrderProcessor.cs:36` — String variable 'summary' is concatenated inside a loop, causing O(n^2) allocations. Use StringBuilder or string.Join instead.
  ```csharp
  summary += item + ",";
  ```
  > **Recommendation:** Accumulate fragments in a System.Text.StringBuilder and call ToString() once after the loop, or use string.Join / string.Create.
- **[WARNING] `DPR004`** `OrderProcessor.cs:39` — Null-forgiving operator '!' suppresses nullability on 'FirstOrDefault(...)' which returns null when absent. Handle null or use the non-default overload.
  ```csharp
  var first = items.FirstOrDefault()!;
  ```
  > **Recommendation:** Check 'HasValue' / 'is not null', use pattern matching ('if (x is { } value)'), or handle the null branch explicitly instead of suppressing with '!'.
