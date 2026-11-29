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
- ⏭ PDF import and annotation

## Stage 6 — Testing and optimisation
- ✅ 47 automated tests, Windows CI for x64/ARM64 installers
- ⏭ Execute `docs/HARDWARE_TESTING.md` on Surface + smartboards; tune palm-rejection thresholds
- ⏭ Input on a background thread (`InputPointerSource`) if UI-thread contention shows in traces
- ⏭ DirectComposition delegated ink trail (native component) if latency measurements justify it
- ⏭ Pen haptics on supported pens (Slim Pen 2)
- ⏭ Thumbnail virtualisation for very large page overviews / libraries
- ⏭ UI automation tests (WinAppDriver / UIA) for panels and library

## Later features (architecture already accommodates)
- Text boxes and typed notes; shapes recognition; handwriting search (Windows handwriting recognition)
- Audio recording synced to ink; PDF import; custom imported templates (`TemplateKind.Image`)
- Sync (OneDrive/self-hosted) using per-page revisions and GUIDs; collaborative notes
- Tags, favourites, locked notes
