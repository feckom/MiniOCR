# Project Memory — MiniOCR

## Goal
Build a lightweight Windows GUI application (**MiniOCR**) for OCR of scanned documents (**JPG** images and **PDF** files) using **MiniCPM-OCR 1.0 (1.3B)**, displaying the recognized text on screen with a **Copy to Clipboard** option.

## Verified Environment
- **OS:** Windows
- **Workspace:** `c:\Projects\MiniOCR`
- **GPU:** NVIDIA GeForce RTX 2060 with Max-Q Design (6144 MiB / 6 GB VRAM), Driver `621.01`
- **.NET SDKs:** `8.0.420`, `9.0.313` (`C:\Program Files\dotnet\dotnet.exe`)
- **C/C++ Toolchain:** MinGW-W64 `gcc`/`g++` `15.2.0`, `cmake` `4.1.0`, `ninja`, `gdb` (`C:\Bin\mingw64\bin`)
- **Other Tools:** `git`, `python` 3.11, `cargo`, `winget`
- **Not Installed Locally:** `nvcc` (`CUDA_PATH`), `VULKAN_SDK`, `cl.exe` (MSVC), `llama-server`, `ollama`, `huggingface-cli`

## Architecture Plan
1. **GUI Frontend:** C# (.NET 8/9 WPF) Windows desktop app
   - File picker & Drag-and-Drop for `.jpg`/`.jpeg`/`.png` and `.pdf`
   - Page/image preview + page navigation for multi-page PDFs
   - OCR output panel with Copy to Clipboard button and status/progress indicator
2. **PDF Rendering:** Convert PDF pages to images (e.g., via `PDFtoImage` / `PdfiumViewer` / `Docnet.Core` NuGet package)
3. **OCR Backend:** `llama.cpp` (`llama-server` prebuilt Windows CUDA binary for RTX 2060)
   - Model: `openbmb/MiniCPM-OCR-1.0-gguf` (e.g., `Q8_0` or `Q4_K_M`) + `mmproj-model-f16-4x.gguf`
   - Communicates via local HTTP OpenAI-compatible vision API (`/v1/chat/completions`)

## Current Status
- [x] Environment & hardware verified
- [x] Local Git repository initialized with pre-change auto-commit workflow
- [x] Session memory files created
- [x] Scaffold C# WPF solution (`MiniOCR.sln`, `src/MiniOCR.App`)
- [x] Implement `.cache` auto-downloader (`CacheAssetManager`), `llama-server` lifecycle (`LlamaServerService`), PDF/image loader (`DocumentLoader`), and WPF UI (`MainWindow`)
- [x] Add `build.bat` and `run.bat` in repository root
- [x] First-run runtime verification (`.cache` auto-download + PDF OCR verified by user)
- [x] Real-time SSE streaming OCR output + collapsible Mini Log (`Expander`)
- [x] Fit-to-Screen preview with mouse-wheel zoom & drag panning
- [x] Page selection (`All pages`, `Current page`, `Custom range`)
- [x] Single-file `MiniOCR.exe` published to root via `build.bat`
- [x] UI localization (`LocalizationService`) for EN (default), SK, PL, DE, CS, RU with dropdown + Apply button, persisted in `.cache/ui-language.txt`
- [x] Removed test PDF `2024_dia_Merciakova.pdf` from Git tracking
- [x] App icon (`src/MiniOCR.App/Assets/app.ico`, multi-size: 16–256 px): list with magnifier and pen. Used as exe icon (`ApplicationIcon`) and window icon (`Icon` in `MainWindow.xaml`)

## Portability & Deployment
- **Portable folder layout:** `MiniOCR.exe` and `.cache/` must sit together in the same folder. The cache path is always `<exe folder>\.cache` (`CacheAssetManager.ResolveCacheDirectory`); there is no search for `MiniOCR.sln`, so a copied folder keeps working.
- **`.cache/` contents:** `llama/llama-server.exe` (+ CUDA DLLs), `models/MiniCPM-OCR-1_0-Q8_0.gguf` (~2.5 GB), `models/mmproj-model-f16-4x.gguf`, `ui-language.txt`. Copy the whole `.cache/` folder to move a fully offline-ready install.
- **First run without `.cache/`:** the app downloads llama.cpp (GitHub API) and both GGUF files (Hugging Face), roughly 3 GB, so internet access is required once.
- **Runtime requirements on target PC:**
  - Windows x64.
  - **.NET 8 Desktop Runtime** (current `build.bat` uses `--no-self-contained`, so the runtime is not bundled).
  - **NVIDIA GPU with CUDA driver** (llama.cpp CUDA build, `--n-gpu-layers 999`, no CPU fallback). About 6 GB VRAM is comfortable; `--ctx-size 16384` is the largest setting.
- **Build:** `build.bat` publishes `MiniOCR.exe` to the repository root. `run.bat` starts it and builds first if the exe is missing.
- **Git:** `.cache/`, `*.gguf`, and `MiniOCR.exe` are ignored and never committed.
- **Open portability items:** self-contained publish (no .NET runtime needed), and a CPU fallback when CUDA is unavailable.
