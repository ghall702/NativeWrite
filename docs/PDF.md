# NativeWrite PDF

A fast PDF viewer and annotator built on PDFium. Its core comes from PDFStudio
(`src/NativeWrite.Pdf/Vendor`, see `THIRD-PARTY-NOTICES.md`).

## Features
- **Viewing**: progressive open (the first page shows before the whole document is parsed), continuous / single-page /
  two-page scrolling, fit width/page, rotation, reading mode, thumbnails (virtualised), outline,
  page jump, per-document memory of page and zoom, several PDFs at once (one window each:
  *Open in new window*, or open another file from Explorer while one is open).
- **Rendering**: a single render thread with priorities and cancellation (`RenderScheduler`). Visible
  pages render first, then neighbours are prefetched. A `BitmapCache` holds a memory budget and gives
  scaled previews while sharp tiles render, and pages above 4096 px render as tiles.
- **Text**: selection, copy, search with highlighted hits (runs in the background, results stream in), highlight / underline /
  strike-through markup as standard PDF annotations.
- **Handwriting**: the same pen engine as notebooks (pressure, palm rejection, tools, lasso, undo).
  PDF pages are pages of an annotation layer whose backgrounds are the rendered PDF pages.
- **Saving**: ink is written as standard `/Ink` annotations (InkList + appearance stream filled with
  non-zero winding), so other PDF readers show and print it. A private `/NWInk` key keeps the
  raw samples so NativeWrite can edit the ink losslessly when it reopens the file. *Save*, *Save as*, *Save annotated
  copy*, *Export flattened PDF* (ink burnt into page content), *Export pages as PNG*, *Convert to
  notebook*, *Print* (Windows print dialog, GDI rendering via PDFium).
- **Edit or copy on open**: opening a PDF asks *Edit this PDF* (changes go into the file) or
  *Work on a copy* (a dated copy next to it, e.g. "Worksheet (copy 3 Dec 2026).pdf"; the master is
  never touched). "Remember for this PDF" makes a master always open as a copy; copies NativeWrite
  made reopen for editing. Default and remembered choices: Settings › PDFs and presentations.
- **Automatic saving into the PDF** (Settings › PDFs and presentations, on by default): about
  1.5 s after you stop writing (at most 8 s while writing continuously) the ink and highlights are
  written into the PDF file itself — background thread, atomic replace, retries while OneDrive or
  antivirus briefly locks the file. The header shows *Saved to PDF* / *Saving…*. Closing the PDF
  finishes the last save instead of asking. Files in a synced folder (OneDrive) therefore carry the
  annotations to other devices. Read-only files are never written (use *Save as…*). If the file
  was changed elsewhere while open (e.g. OneDrive synced a version from another computer),
  NativeWrite stops and asks: **Keep both** (your version saved as a dated copy next to it) or
  **Replace**.
- **Passwords**: protected PDFs ask for the password. Wrong passwords are re-prompted.

## Security defaults
| Active content | Behaviour |
|---|---|
| Embedded JavaScript | **Never executed.** The bundled PDFium build has no JavaScript engine (non-V8), and the form environment is created with no JS platform. |
| Launch actions (`/Launch`, run a program/open a file) | **Ignored.** Only go-to-page and URI actions are handled. |
| Links to web/mail (`http`, `https`, `mailto`) | Open only after a confirmation dialog showing the full address. Other schemes are ignored. |
| Form fields | Drawn; typing into forms is not offered in v1. |
| Embedded files / attachments | Not opened or extracted. |
| Remote content (`/URI` fonts, XFA) | Not fetched. |

## Lazy loading
Opening a PDF loads PDFium only, and never the presentation engine or its native library. Opening a
presentation never touches PDFium. Each engine is loaded on first use.

## Known limitations
- Form filling, digital-signature validation, redaction and page reordering aren't part of v1
  (PDFStudio has the code paths; they'd need NativeWrite UI).
- Not yet verified on Windows hardware (see `HARDWARE_TESTING.md`).
