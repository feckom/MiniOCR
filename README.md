# MiniOCR

A lightweight Windows desktop app for OCR of scanned documents. Open a JPG/JPEG image or a PDF, run OCR, and copy the recognized text as Markdown.

The OCR runs fully locally through [llama.cpp](https://github.com/ggml-org/llama.cpp) (`llama-server`) with the **MiniCPM-OCR 1.0 (1.3B)** vision model.

![MiniOCR main window](docs/screenshots/main-window.png)

## Features

- Open JPG/JPEG images and PDF files (drag & drop or file picker).
- Each PDF page is rendered and previewed; page navigation for multi-page documents.
- Page selection: all pages, current page, or a custom range.
- Real-time streaming OCR output with a live token/character counter.
- Recognized text shown as Markdown, with **Copy Text** to the clipboard.
- Fit-to-screen preview with mouse-wheel zoom and drag panning.
- Dark and light themes (toggle button; follows the Windows theme at startup).
- Automatic first-run download of the llama.cpp runtime and model files.
- Portable: the app and its `.cache/` folder can be moved together to another PC.

## Technologies

- C# / .NET 8, WPF (Windows desktop UI)
- [PDFtoImage](https://www.nuget.org/packages/PDFtoImage) for PDF page rendering
- llama.cpp `llama-server` (CUDA build) with the MiniCPM-OCR GGUF model and its `mmproj` file

## Architecture

```
MiniOCR.App (WPF)
├── MainWindow.xaml(.cs)          UI, preview, OCR run/cancel, clipboard
├── App.xaml(.cs)                 Global exception handling, theme resources
└── Services/
    ├── CacheAssetManager.cs      Downloads llama.cpp, CUDA DLLs and models into .cache/
    ├── LlamaServerService.cs     Starts llama-server, streams requests over local HTTP
    ├── DocumentLoader.cs         Loads JPG/PNG/WebP and renders PDF pages on demand
    └── LocalizationService.cs    UI strings
```

At runtime the app starts `llama-server.exe` on localhost with `--mmproj`, sends each page as an image to its OpenAI-compatible `/v1/chat/completions` endpoint, and streams the result into the UI. The server process is bound to a Windows Job Object so it closes with the app.

## Requirements

- Windows 10/11 x64
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)
- NVIDIA GPU with a CUDA-capable driver. About 6 GB VRAM is comfortable. There is no CPU fallback yet.
- Internet access on the first run (about 3 GB of downloads).

## Installation and build

```bat
git clone https://github.com/feckom/MiniOCR.git
cd MiniOCR
build.bat
```

`build.bat` publishes a single-file `MiniOCR.exe` into the repository root. Building from source requires the .NET 8 SDK.

## Usage

1. Run `run.bat` (or `MiniOCR.exe`). If the exe is missing, `run.bat` builds it first.
2. On the first OCR run, the app downloads llama.cpp and the model into `.cache/` next to the exe.
3. Click **Open JPG / PDF...** or drag a file onto the window.
4. Choose the page scope in **Pages**.
5. Click **Run OCR**. Text appears in the right panel as it is generated.
6. Click **Copy Text** to copy the result.

The `.cache/` folder layout:

```
.cache/
├── llama/                    llama-server.exe and CUDA DLLs
├── models/                   MiniCPM-OCR-1_0-Q8_0.gguf, mmproj-model-f16-4x.gguf
└── ui-language.txt
```

To use the app offline on another PC, copy `MiniOCR.exe` and the whole `.cache/` folder together.

## Screenshots

The screenshot above is the main window with no document loaded. Screenshots of OCR results are not included yet.

## Known limitations

- Windows only; the OCR backend requires an NVIDIA GPU with CUDA. No CPU fallback.
- The app needs the .NET 8 Desktop Runtime unless you build a self-contained package (not yet configured).
- Output is Markdown produced by the model; accuracy depends on scan quality.
- Model accuracy was compared only on a small set of scanned pages.
- No automated tests yet.

## Third-party components and licenses

MiniOCR's own license is not yet chosen; the repository currently has no LICENSE file.

Third-party components keep their own licenses and are not covered by this repository:

- **llama.cpp** (`llama-server`) and its CUDA runtime files: downloaded at runtime from its GitHub releases.
- **MiniCPM-OCR 1.0** model weights and `mmproj` file: downloaded at runtime from Hugging Face. Check the model card for its license and terms before commercial use.
- **PDFtoImage** and its dependencies: NuGet packages with their own licenses.

Model weights and runtime binaries are not stored in this repository.
