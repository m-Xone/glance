# Glance — Space-to-preview for Windows Explorer

Select a file in File Explorer (or on the desktop) and press **Space** to preview it instantly,
the way Quick Look works on macOS. Press **Space**, **Esc**, or the ✕ to close.

Native build: a single small .NET app that uses only components already in Windows —
WebView2 (Edge) for HTML/SVG/Markdown/Word/PowerPoint, `Windows.Data.Pdf` for PDF, the
Windows Imaging Component for pictures, and the shell's own COM interfaces to find the selected file.
No Python, no Qt, no third-party renderers. Install footprint is about 27 MB (24 MB of that is the
Windows SDK projection assembly); the installer is a 5 MB MSI.

## Install

Download the MSI from [Releases](https://github.com/m-Xone/glance/releases) and double-click it (per-user install, no admin prompt). It:

- copies the app to `%LocalAppData%\Programs\Glance`
- adds a **Run** registry entry so Glance starts with Windows (toggle in the tray menu)
- adds a Start-menu shortcut and launches Glance right away

Uninstall from *Settings → Apps* like any other program. Requires Windows 10 2004+ / Windows 11 with
the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (Windows prompts
with a download link if it is missing) and the WebView2 runtime (ships with Windows 11 / Edge).

Silent install: `msiexec /i Glance-2.0.1.msi /qn`

## Keys (while the preview is focused)

| Key | Action |
| --- | --- |
| Space / Esc | Close |
| ← → | Previous / next page (PDF, slides, sheets); scroll horizontally otherwise |
| ↑ ↓ / PgUp PgDn / Home End | Scroll |
| Enter / Ctrl+O | Open in the default app |
| Ctrl+C | Copy selected text |

While the preview is open you can click other files in Explorer: the preview follows the selection.
Switching to another app closes the preview. The window sizes itself to the content.

## What it previews

| Type | Renderer |
| --- | --- |
| PNG, JPEG, GIF (animated), BMP, WebP, ICO, TIFF, HEIC | Windows Imaging Component, fit to window |
| SVG, HTML | WebView2 (Edge) |
| PDF | `Windows.Data.Pdf`, continuous scroll + page navigation |
| Word `.docx` | built-in OpenXML → HTML converter |
| Excel `.xlsx`, CSV / TSV | built-in OpenXML reader → native grid, one tab per sheet (← →) |
| PowerPoint `.pptx` | built-in OpenXML → HTML slides, one at a time (← →) |
| Markdown | built-in Markdown → HTML |
| Text & code (`.py .c .h .go .rs .js .json .yaml …`, anything that looks like text) | native text box with syntax highlighting |
| Folders, ZIP, everything else | Windows thumbnail/icon + size/date (+ folder or archive listing) |

Legacy binary Office formats (`.doc`, `.xls`, `.ppt`) show the info card only.

## Command line

`Glance.exe <file>` previews a file in the running instance; `Glance.exe --quit` stops it.

## Build

```
powershell -ExecutionPolicy Bypass -File build.ps1
```

Needs the .NET 10 SDK (`dotnet`). Produces `publish\` (the app) and `dist\Glance-<version>.msi`
(WiX 5, restored from NuGet automatically).

## Layout

- `src/Glance/` — the app
  - `Program.cs` — entry point, tray icon, keyboard hook wiring, named-pipe IPC
  - `KeyboardHook.cs` — WH_KEYBOARD_LL hook; swallows Space only when Explorer's file list has focus
  - `ExplorerSelection.cs` — IShellWindows → IShellBrowser → IShellView selection (works for cloud-sync folders and tabs)
  - `PreviewForm.cs` — the pop-up window, sizing, key handling, follow-selection polling
  - `Viewers.cs`, `WebPdfViews.cs` — image / text / sheet / info / WebView2 / PDF viewers
  - `Office.cs`, `Markdown.cs`, `Highlighter.cs`, `Files.cs` — converters and readers
- `installer/` — WiX package
- Log: `%LocalAppData%\Glance\glance.log`

The original Python/Qt implementation is in the history at
[`e43b7d5`](https://github.com/m-Xone/glance/tree/e43b7d558cfdb00223e6333943a9e8c060bfb160).
