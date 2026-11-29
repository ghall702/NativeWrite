# Roadmap

Status of the initial specification and what comes next. ✅ implemented · 🟡 partial · ⏭ planned.

## Stage 1 — Technical foundation
- ✅ Native WinUI 3 project (x64 + ARM64), code-only UI
- ✅ GPU rendering (Win2D): wet swap chain + cached dry layer
- ✅ Pen/touch/mouse separation, palm rejection, finger-drawing mode
- ✅ Pressure-sensitive vector ink with configurable pressure curves
- ✅ Smooth pan/zoom with kinetic scrolling and focal-point pinch
- ✅ CPU benchmarks (`bench/`); ⏭ on-device benchmark results (Surface ARM64/x64)

## Stage 2 — Document engine
- ✅ A4 pages, page virtualisation (viewport culling, cache eviction), vector strokes
- ✅ Page navigation, undo/redo (300 steps), automatic saving, crash recovery

## Stage 3 — Samsung Notes-inspired UX
- ✅ White toolbar, pen/highlighter/eraser/lasso panels, colours, thickness presets, favourites
- ✅ Note style (covers, 4 categories + covers, apply scope), Page settings, template previews
- ✅ Device-specific layouts (tablet / smartboard / desktop), left-handed option, teaching mode
- 🟡 Pencil grain texture (currently pressure → opacity) ⏭ textured brush
- ⏭ Dark theme (UI chrome; paper colours already supported)

## Stage 4 — Windows integration
- ✅ NativeWrite Capture: pinnable taskbar shortcut, tray icon, global hotkey, autostart
- ✅ Display / window / region / all-displays capture; insertion, locking, crop, annotation layout
- ⏭ Windows Graphics Capture backend (occluded windows, HDR, yellow-border-free on Win11 24H2)
- ⏭ Taskbar jump list on the main app ("Capture screen", recent notes)

## Stage 5 — Library and portability
- ✅ Library with folders, search, recent, trash; portable library folder; relocation
- ✅ PDF (vector) and PNG export, `.nwnote` editable format, installer + uninstaller
- ⏭ Code signing (removes SmartScreen warning); MSIX option for managed school deployment
- ✅ PDF import and annotation (NativeWrite PDF, Phase 2)

## Stage 6 — Testing and optimisation
- ✅ 62 automated tests (+7 Rust bridge tests), Windows CI for x64/ARM64 installers
- ⏭ Execute `docs/HARDWARE_TESTING.md` on Surface + smartboards; tune palm-rejection thresholds
- ⏭ Input on a background thread (`InputPointerSource`) if UI-thread contention shows in traces
- ⏭ DirectComposition delegated ink trail (native component) if latency measurements justify it
- ⏭ Pen haptics on supported pens (Slim Pen 2)
- ⏭ Thumbnail virtualisation for very large page overviews / libraries
- ⏭ UI automation tests (WinAppDriver / UIA) for panels and library

## Phase 2 — NativeWrite PDF + NativeWrite Presenter
- ✅ Unified document architecture (annotation layers over PDF pages / slides, one ink engine)
- ✅ PDF viewer: progressive open, scheduler + cache, thumbnails, outline, search, text markup,
  ink saved as standard `/Ink` annotations, flatten, print, PNG/notebook export, passwords, multiple windows
- ✅ Safe defaults: no PDF JavaScript, no launch actions, confirmed external links
- ✅ DeckCraft engine bridge (Rust C ABI, pinned upstream, unmodified) with PPTX edit/save
- ✅ Presenter edit mode, built-in show with transitions/animations, presenter view, per-slide ink, commit to PPTX
- ✅ External engines: PowerPoint COM, DeckCraft app control channel, LibreOffice/OpenOffice + ink overlay, fallback + guidance
- ✅ File associations via ProgIDs/OpenWithProgids/Capabilities only; Default apps button
- ✅ Capture → new slide / separate window beside a PDF; tray "save as image" and "copy to clipboard"
- 🟡 Hardware verification (Surface Go 2 minimum device, Surface Pro, smartboards) — **not yet run**
- ⏭ Media playback and clickable hyperlinks in the built-in show (DeckCraft's media crate through the bridge)
- ⏭ `.odp` and `.pptm` once DeckCraft supports them; PDF form filling, page reordering, redaction
- ⏭ Show ink from external engines committed automatically (currently kept for the session)
- ⏭ GPU slide rendering (vello on wgpu) for 4K at 120 Hz

## Later features (architecture already accommodates)
- Text boxes and typed notes; shapes recognition; handwriting search (Windows handwriting recognition)
- Audio recording synced to ink; PDF import; custom imported templates (`TemplateKind.Image`)
- Sync (OneDrive/self-hosted) using per-page revisions and GUIDs; collaborative notes
- Tags, favourites, locked notes
