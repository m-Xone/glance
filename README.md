# Glance — Space-to-preview for Windows Explorer

Select a file in File Explorer (or on the desktop) and press **Space** to preview it instantly,
the way Quick Look works on macOS. Press **Space** or **Esc** to close (or use the ✕ button).

## Install

```
powershell -ExecutionPolicy Bypass -File install.ps1
```

This copies the app to `%LOCALAPPDATA%\Glance`, creates a private Python environment there,
adds a **Startup** shortcut (so Glance is always running after login) and launches it.
Glance sits in the tray as a blue eye icon; right-click it for *Run at startup*, *Quit*, etc.

Requires Python 3.10+ on PATH (https://www.python.org/downloads/). Nothing else.

Uninstall: `powershell -ExecutionPolicy Bypass -File uninstall.ps1`

## Keys (while the preview is focused)

| Key | Action |
| --- | --- |
| Space / Esc | Close |
| ← → | Previous / next page (PDF, slides, sheets); scroll horizontally otherwise |
| ↑ ↓ / PgUp PgDn / Home End | Scroll |
| Enter / Ctrl+O | Open in the default app |
| Ctrl+C | Copy selected text |

While the preview is open you can click other files in Explorer: the preview follows the selection.
Switching to another app closes the preview.

## What it previews

| Type | Renderer |
| --- | --- |
| PNG, JPEG, GIF (animated), BMP, WebP, ICO, TIFF | Qt image, fit to window |
| SVG, HTML | Chromium (QtWebEngine) |
| PDF | PyMuPDF, continuous scroll + page navigation |
| Word `.docx` | mammoth → HTML |
| Excel `.xlsx`, CSV / TSV | openpyxl → table, one tab per sheet (← → switch sheets) |
| PowerPoint `.pptx` | python-pptx → one HTML slide at a time (← → change slides) |
| Markdown | python-markdown with GitHub-ish styling |
| Text & code (`.py .c .h .go .rs .js .json .yaml …`, anything that looks like text) | syntax-highlighted text |
| Folders, ZIP, everything else | Windows thumbnail/icon + size/date (+ folder or archive listing) |

Legacy binary Office formats (`.doc`, `.xls`, `.ppt`) show the info card only.

## Command line

`glance.py <file>` shows a preview in the running instance (useful from a terminal).

## Files

- `glance.py` — window, tray icon, keyboard hook wiring, Explorer-selection polling
- `keyhook.py` — WH_KEYBOARD_LL hook (only swallows Space when Explorer's file list has focus)
- `explorer.py` — Shell.Application COM: which file is selected in the foreground Explorer / desktop
- `viewers.py` — the viewer widgets
- `convert.py` — docx / pptx / xlsx / markdown → HTML or tables
- Log: `%LOCALAPPDATA%\Glance\glance.log`
