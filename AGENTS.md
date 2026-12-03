# Project Agent Instructions (MiniOCR)

## Language
- All source code, default UI labels, comments, documentation, Markdown files, and Git commit messages MUST be written in **English**.
- Localized UI translations (SK, PL, DE, CS, RU) are maintained exclusively in `LocalizationService.cs`, with English (`en`) as the default fallback.

## Mandatory Pre-Change Git Auto-Commit
- **Before making any file or code changes**, always commit any existing uncommitted changes to the local Git repository:
  ```powershell
  powershell -ExecutionPolicy Bypass -File scripts/pre-change-commit.ps1 -Message "checkpoint before <brief description>"
  ```
- Never skip this step when the working tree has pending changes.

## Session Memory
- Read `PROJECT_MEMORY.md` and `SESSION_LOG.md` at the start of every session to restore full context.
- Update `PROJECT_MEMORY.md` when architecture, dependencies, or environment setup changes.
- Append a brief entry to `SESSION_LOG.md` at the end of each milestone.

## Tech Stack
- **Application:** Windows GUI in **C# (.NET 8/9, WPF)**
- **OCR Engine:** **MiniCPM-OCR 1.0 (1.3B)** via `llama.cpp` (`llama-server` with `--mmproj`)
- **Inputs (v1):** JPG/JPEG (and common image formats), PDF (rendered per page)
- **Outputs (v1):** On-screen text/Markdown preview with Copy to Clipboard
