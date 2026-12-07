# Session Log

## 2026-11-27
- Verified local toolchain and hardware:
  - .NET 8.0.420 & 9.0.313, MinGW-W64 15.2.0, CMake 4.1.0, Ninja, Git, Python 3.11
  - NVIDIA GeForce RTX 2060 Max-Q (6 GB VRAM)
- Confirmed MiniCPM-OCR 1.0 (1.3B) GGUF support via `llama.cpp` (`openbmb/MiniCPM-OCR-1.0-gguf` + `mmproj-model-f16-4x.gguf`).
- Decided on English for all code, UI, and documentation.
- Target v1 scope: Windows GUI (C# WPF) accepting JPG and PDF inputs, displaying OCR output on screen with Copy to Clipboard.
- Initialized local Git repository, `.gitignore`, session memory files (`AGENTS.md`, `PROJECT_MEMORY.md`, `SESSION_LOG.md`), and `scripts/pre-change-commit.ps1`.
- Completed Phase 1 implementation:
  - Added `build.bat` and `run.bat` in root, updated `.gitignore` to ignore `.cache/`.
  - Created `MiniOCR.sln` and `src/MiniOCR.App` (.NET 8 WPF, `PDFtoImage` 5.0.0).
  - Implemented `CacheAssetManager` to verify `.cache/llama/llama-server.exe` and `.cache/models/` (`MiniCPM-OCR-1_0-Q8_0.gguf`, `mmproj-model-f16-4x.gguf`) and auto-download missing assets.
  - Implemented `LlamaServerService`, `DocumentLoader` (JPG/PNG/BMP/WEBP + multi-page PDF rendering), and `MainWindow` with drag-and-drop, page preview, OCR output, and Copy to Clipboard.
  - Verified `dotnet build MiniOCR.sln -c Release --no-restore` succeeds with 0 warnings and 0 errors.
- Fixed `CacheAssetManager` to query `ggml-org/llama.cpp/releases?per_page=15` so it finds the latest Windows CUDA x64 build (`b12810`+) even when `releases/latest` points to a non-CUDA tag.
- Verified `.cache` auto-download and multi-page PDF OCR works end-to-end.
- Implemented UX & feature upgrade:
  - Real-time SSE streaming (`stream: true`) in `LlamaServerService` with live token/character counter in status bar.
  - Collapsible `Mini Log` (`Expander`) displaying timestamped app and `llama-server` logs.
  - Fit-to-Screen preview by default with mouse-wheel zoom (100%–800%), drag panning, and `Fit` reset button.
  - Page selection (`All pages`, `Current page`, `Custom range` e.g. `1, 3-5`).
- Updated `build.bat` / `run.bat` to publish single-file `MiniOCR.exe` directly into the repository root.
- Added `LocalizationService` supporting English (default), Slovak, Polish, German, Czech, and Russian UI translations with a toolbar dropdown + Apply button, persisted in `.cache/ui-language.txt`.

## 2026-11-29
- Reviewed portability of the standalone build; identified runtime, cache-location, and GPU requirements.
- Removed test PDF `2024_dia_Merciakova.pdf` from Git tracking.
- `CacheAssetManager.ResolveCacheDirectory` now always uses `.cache` next to the executable (no `.sln` search).
- Expanded `PROJECT_MEMORY.md` with a Portability & Deployment section. Solution builds with 0 warnings and 0 errors.

## 2026-11-29 (later)
- Purged `2024_dia_Merciakova.pdf` from full Git history (git filter-branch; commit hashes rewritten) and removed personal-data test outputs from scratchpad.
- Measured per-page PDF render at 200 DPI: about 0.08 s vs about 10 s OCR per page, so a render/OCR pipeline would save under 1%. Not implemented.
- Tested llama-server `--flash-attn on --batch-size 2048 --ubatch-size 2048` on fresh images: TTFT about 3.6 s and total about 5.9 s, no gain versus baseline (about 3.6 s / 5.8 s). Not adopted.
- Model comparison on real scanned pages: Q4_K_M about 13-15% faster decode but about 4-5% output difference versus Q8_0. Kept Q8_0.

## 2026-12-01
- Added app icon `src/MiniOCR.App/Assets/app.ico` (list with magnifier and pen above it), generated with Pillow. Wired into `MiniOCR.App.csproj` (`ApplicationIcon` + `Resource`) and `MainWindow.xaml` (`Icon`). Solution builds with 0 warnings and 0 errors; root `MiniOCR.exe` republished.

- Completed full code audit and applied fixes & optimizations:
  - `LocalizationService` & `AGENTS.md`: added missing UI/service localization keys and aligned language documentation.
  - `CacheAssetManager`: added CUDA DLL completeness checks (`ggml-cuda.dll`, `cudart64_*.dll`, `cublas64_*.dll`), `IDisposable`, idle read timeouts, async ZipSlip-safe extraction, and `ArrayPool<byte>`.
  - `LlamaServerService`: bound `llama-server.exe` to a Windows Kill-on-Close Job Object, added failure/cancellation teardown, circular `stderr` buffer, and zero-LOH chunked Base64 streaming JSON request body.
  - `DocumentLoader`: switched to on-demand LRU PDF page rendering (`LoadedDocument`), JPEG encoding, EXIF orientation normalization, image validation, and 2800px long-edge resolution capping.
  - `MainWindow` & `App` & `build.bat`: fixed `_isBusy` races, load cancellation, `LostMouseCapture`, clipboard retry on `COMException`, `BitmapSource` LRU cache, throttled UI streaming/logs, global exception handlers, and isolated `publish\win-x64` output in `build.bat`. Verified `build.bat` succeeds with 0 warnings and 0 errors.

## 2026-12-02
- Converted the one-way "Light Theme" button into a Dark/Light toggle (`ThemeToggleButton`). The label shows the mode it switches to; state is tracked in `_isLightTheme`, initialized from the Windows app theme setting.
- Added `DarkTheme` localization key (EN/SK/PL/DE/CS/RU) in `LocalizationService.cs`.
- Fixed missing `using System.Windows.Media;` in `MainWindow.xaml.cs` that broke the build. Solution builds with 0 errors and 0 warnings; root `MiniOCR.exe` republished.
- Dark mode: default buttons now use a theme-aware template (`App.xaml`, dynamic `ButtonBackgroundBrush`/`ButtonForegroundBrush`/`ButtonBorderBrush`), so they are dark in dark mode. Explicit blue/red action buttons keep their colors.
- Title bar follows the theme via DWM (`DwmSetWindowAttribute` dark mode, plus caption/text color on Windows 11).
- Solution builds with 0 errors and 0 warnings; root `MiniOCR.exe` republished.
- Dark mode: ComboBoxes (language, page scope) and their dropdown lists now use theme-aware templates and brushes (`App.xaml`). Solution builds with 0 errors and 0 warnings; root `MiniOCR.exe` republished.

## 2026-12-06
- Bug-fix audit and fixes:
  - `App.xaml`: forwarded `Background`/`BorderBrush`/`BorderThickness` to the `ComboBox` `ToggleButton` so the closed box properly uses dark-mode brushes, and added disabled opacity trigger.
  - `MainWindow.xaml`: bound `PageRangeTextBox` colors (`Background`, `Foreground`, `BorderBrush`, `CaretBrush`) to dynamic theme brushes for Dark Mode.
  - `LocalizationService.cs`: fixed misleading `LoadedSinglePage` message (said "Starting OCR..." even though OCR waits for the user to click Run OCR).
  - `MainWindow.xaml.cs`: prevented stale `FlushStreamingDeltaToUi` timer callbacks from running after OCR cancellation/error and overwriting status/progress; ensured `uiFlushTimer` is disposed via `await using`.
  - `DocumentLoader.cs`: fixed `LoadedDocument.Dispose()` race with `GetPageAsync()` (`ObjectDisposedException` on `_renderLock.Release()`), preserved alpha during high-res downscaling so transparent PNGs composite onto white instead of black, and normalized `.webp` via SkiaSharp so WPF preview always decodes reliably.
- Verified `build.bat` succeeds with 0 warnings and 0 errors; root `MiniOCR.exe` republished.
