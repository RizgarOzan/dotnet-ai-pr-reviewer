# SONUC.md — dotnet-ai-pr-reviewer

- **Repo Linki:** https://github.com/RizgarOzan/dotnet-ai-pr-reviewer
- **Geliştirici:** Rızgar Ozan (GitHub: `RizgarOzan`, Hacettepe BÖTE 2027, Ankara)

## Ne Yapıldı?

Microsoft / .NET ekosistemine yönelik, **.NET 8 (C# 12)** ve **Roslyn (`Microsoft.CodeAnalysis.CSharp` 4.11.0)** kullanarak C# Pull Request diff'lerindeki yaygın üretim hatalarını tespit eden, **SARIF 2.1.0**, **Markdown** ve **JSON** çıktısı üreten tam çalışan bir CLI ve GitHub Action geliştirildi:

1. **`.NET 8.0.428` SDK kurulumu:** `~/.dotnet` altına resmi `dotnet-install.sh` ile ücretsiz kuruldu.
2. **8 Özel Roslyn `DiagnosticAnalyzer` Kuralı (`DotnetAiPrReviewer.Analyzers`):**
   - `DPR001`: `async void` metot/local function/lambda tespiti (standart `(object, *EventArgs)` UI event handler'ları hariç).
   - `DPR002`: Doğrudan `new HttpClient()` kullanımı (özellikle `using` içinde soket tükenmesi riski; `static` paylaşımlı örnekler hariç).
   - `DPR003`: `IDisposable` / `IAsyncDisposable` yerel kaynak sızıntısı (`using`, `.Dispose()`, return/field/wrapper sahiplik devri izlenir).
   - `DPR004`: Kontrolsüz `Nullable<T>.Value` erişimi ve riskli `!` kullanımları (`(x as T)!`, `FirstOrDefault()!`, `Find()!` vb.; `HasValue`, `is not null`, `is TypeName`, `??=` korumalarını tanır).
   - `DPR005`: Sync-over-async bloklama (`.Result`, `.Wait()`, `.GetAwaiter().GetResult()`; `IsCompleted*` hızlı yolu hariç).
   - `DPR006`: Boş `catch` blokları (açıklama yorumu veya `when (...)` filtresi olanlar hariç).
   - `DPR007`: `CommandText`, `SqlCommand`, `FromSqlRaw`, `ExecuteSqlRaw` içinde string interpolation / concatenation / `string.Format` ile SQL enjeksiyon riski.
   - `DPR008`: Döngü içinde dış kapsamdaki `string` değişkenine `+=` birleştirme ($O(n^2)$ bellek tahsisi).
3. **Roslyn Yerleşik Nullable Akış Uyarıları:** `.csproj` / `Directory.Build.props` içindeki `<Nullable>enable</Nullable>` veya `#nullable enable` tespit edilerek `CS8600`, `CS8602`, `CS8603`, `CS8604`, `CS8618`, `CS8625` derleyici uyarıları doğrudan raporlanır.
4. **PR Diff Filtreleme + SARIF 2.1.0 + GitHub Action (`DotnetAiPrReviewer.Core`, `DotnetAiPrReviewer.Cli`, `action.yml`, `docs/ci-workflow-example.yml`):**
   - `UnifiedDiffParser` (`--diff` ve `--git-base`/`--git-head`) ile yalnızca PR'da eklenen/değişen satırlardaki bulgular raporlanır.
   - GitHub Code Scanning uyumlu **SARIF 2.1.0** (`partialFingerprints`, `ruleIndex`, 1-tabanlı `region`, `helpUri`) ve PR yorumu için **Markdown** raporu üretir.
5. **xUnit Test Paketi (`DotnetAiPrReviewer.Tests`):** 20 birim ve uçtan uca CLI/git-diff/SARIF testi.

## Ölçülen Sonuçlar (Gerçek Komut Çıktıları)

- **Derleme:** `dotnet build --configuration Release` → `0 Warning(s), 0 Error(s)`.
- **xUnit Testleri:** `dotnet test --configuration Release --no-build` → **20/20 Passed** (`Failed: 0, Skipped: 0, Duration: 1 s`).
- **Kendi Kod Taraması (`src/`):** 16 C# dosyası, 2.730 LOC, `1.205 ms`, **0 bulgu**.
- **Örnek PR Diff (`samples/` + `samples/sample-pr.patch`):** 1 dosya, 21 değişen satır, `997 ms`, **7 bulgu** (`DPR001=1, DPR002=1, DPR003=1, DPR004=2, DPR005=1, DPR008=1`); diff dışındaki eski `LegacySwallow()` doğru şekilde hariç tutuldu.
- **4 Gerçek Açık Kaynak C# Reposunda Ölçüm (`--no-tests`, `--nullable-mode auto`):**

| Repo | Commit | Dosya | LOC | Süre | Bulgu | Kural Dağılımı |
|---|---|---:|---:|---:|---:|---|
| `DapperLib/Dapper` | `b5e17f9` | 102 | 16.115 | 3.497 ms | 17 (4 err, 13 warn) | `DPR003=5, DPR005=4, DPR006=4, DPR007=4` |
| `App-vNext/Polly` | `4384160` | 478 | 42.587 | 5.068 ms | 9 (0 err, 9 warn) | `DPR002=5, DPR003=2, CS8603=1, DPR004=1` |
| `serilog/serilog` | `271a44a` | 444 | 41.335 | 4.476 ms | 13 (0 err, 13 warn) | `DPR008=6, CS8602=1, CS8603=1, CS8604=1, DPR003=1, DPR004=1, DPR005=1, DPR006=1` |
| `dotnet/eShop` | `f75cb1d` | 486 | 20.845 | 2.919 ms | 23 (7 err, 16 warn) | `DPR006=10, DPR001=7, DPR003=3, DPR002=2, DPR004=1` |
| **Toplam** | — | **1.510** | **120.882** | **15.960 ms** | **62** | **~7.574 LOC/sn** |

- Gerçek repolardaki bulgular elle incelenerek 3 yanlış pozitif örüntüsü (`Serilog`'da `catch ... when (LogCompletion(...))` istisna filtresi, `Polly`'de `x is TimeSpan v` desen eşleme ve `_correlationId ??= ...` koruması) tespit edilip düzeltildi ve xUnit regresyon testleri eklendi.

## Eksikler ve Sınırlamalar (Dürüst Değerlendirme)

1. **Üçüncü parti NuGet referansları çözümlenmiyor:** Hız ve `dotnet restore` gerektirmemek adına derlemeler yalnızca .NET 8 BCL (`TRUSTED_PLATFORM_ASSEMBLIES`) ile çalışır. Bu yüzden dış paketlerden gelen özel `IDisposable` tipleri, proje içinde tanımlı değilse yalnızca bilinen tip listesiyle yakalanır; tam `MSBuildWorkspace` entegrasyonu ileride eklenebilir.
2. **Metot içi (intraprocedural) veri akışı:** `DPR003` (`IDisposable`) ve `DPR004` (`Nullable<T>.Value`) kuralları metotlar arası tam veri akışı (interprocedural CFG/IOperation dataflow) yerine metot içi sözdizim + semantik analiz kullanır.
3. **MAUI / WPF yaşam döngüsü override'ları:** `dotnet/eShop` taramasında görüldüğü gibi `.NET MAUI`'deki `protected override async void OnAppearing()` / `OnStart()` gibi çerçeve zorlamalı `void` override'ları varsayılan olarak `DPR001` üretir (istenirse `--disable-rule DPR001` veya güvenli fire-and-forget sarmalayıcı ile yönetilebilir).
4. **İsimdeki "AI" kısmı:** Ücretli API kullanılmadığı için araç varsayılan olarak tamamen deterministik Roslyn statik analiz + kural tabanlı düzeltme önerileriyle çalışır; LLM tabanlı ek açıklama katmanı eklenmemiştir ve README'de bu açıkça belirtilmiştir.
5. **GitHub Actions CI dosyası konumu:** Mevcut `gh` OAuth token'ında `workflow` scope'u bulunmadığından `.github/workflows/ci.yml` push edilemedi; CI şablonu `docs/ci-workflow-example.yml` olarak eklendi (`workflow` yetkili bir oturumla `.github/workflows/ci.yml` yoluna kopyalanarak etkinleştirilebilir). `action.yml` kök dizinde gerçek GitHub Action olarak yayınlandı.
