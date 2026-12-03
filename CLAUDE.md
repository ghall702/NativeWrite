# NativeWrite — engineering guide

Native Windows handwriting app (notebooks, **NativeWrite PDF**, **NativeWrite Presenter**) whose UX follows Samsung Notes on Galaxy tablets, adapted to Surface
devices, smartboards and desktops. **Priorities, in order: handwriting feel → responsiveness →
Samsung Notes-like UX.** Every change should be judged against them.

## Repository layout

| Path | Responsibility | Platform |
|---|---|---|
| `src/NativeWrite.Core` | Ink model + geometry, input routing, document model, undo, page layout/viewport, templates, device profiles, preferences, binary page codec, PNG encoder, perf stats | `net10.0` (any OS) |
| `src/NativeWrite.Storage` | `.nwnote` files, note library (folders, trash, search, relocation), index cache, autosave, preferences store | `net10.0` |
| `src/NativeWrite.Export` | PDF writer/exporter (vector ink, true page sizes) | `net10.0` |
| `src/NativeWrite.Pdf` | PDF engine: vendored PDFStudio core (PDFium interop, scheduler, cache, annotations), `PdfSession`, `/Ink` store | `net10.0` |
| `src/NativeWrite.Present` | Presentation engine wrapper (`DeckEngine` over `nwdeck`), per-slide annotations, provider selection | `net10.0` |
| `native/nwdeck` | Rust cdylib: C ABI over unmodified DeckCraft crates (pinned rev, see `docs/DECKCRAFT.md`) | Rust |
| `src/NativeWrite.Ipc` | Named-pipe protocol between the capture companion and the app | `net10.0` |
| `src/NativeWrite.App` | WinUI 3 shell, Win2D rendering, editor, panels, library, onboarding, settings | `net10.0-windows10.0.22621` |
| `src/NativeWrite.Capture` | NativeWrite Capture tray/taskbar companion (pure Win32, AOT-ready) | `net10.0-windows10.0.22621` |
| `tests/NativeWrite.Tests` | xUnit tests for all `net10.0` libraries | any OS |
| `bench/NativeWrite.Benchmarks` | CPU hot-path benchmarks | any OS |
| `tools/` | README showcase renderer (real engine output → `docs/images`, run `tools/render-showcase.sh`) | any OS |
| `installer/` + `build.ps1` | Inno Setup installer, publish script | Windows |
| `docs/` | Architecture, file format, performance, hardware testing, roadmap | — |

## Build & test

```bash
cargo build --release --manifest-path native/nwdeck/Cargo.toml   # needed before the tests (Presenter)
dotnet test tests/NativeWrite.Tests                       # any OS
dotnet run -c Release --project bench/NativeWrite.Benchmarks
dotnet build src/NativeWrite.App                          # compile-check on Linux/macOS too
./build.ps1                                               # Windows: tests + x64/arm64 publish + installers
```
On non-Windows hosts the Windows projects only compile (Directory.Build.props sets
`EnableWindowsTargeting`; the App csproj disables PRI generation and self-contained packaging there
because MakePri/XamlCompiler are Windows executables). CI (`.github/workflows/windows.yml`) does the
real Windows build, x64 and ARM64, and produces installers.

## Architectural decisions (keep unless profiling/requirements say otherwise)

1. **Code-only WinUI 3 (no .xaml files).** Removes XAML parse cost at startup and lets the whole UI
   compile on any OS against the real SDK reference assemblies. `App` implements
   `IXamlMetadataProvider` via `XamlControlsXamlMetaDataProvider`; `DISABLE_XAML_GENERATED_MAIN` +
   our own `Program.Main`. Don't add `.xaml` files (they would break the Linux compile check).
2. **Custom ink pipeline instead of InkCanvas/InkPresenter** — WinUI 3 has no InkCanvas and
   `InkPresenter`/`CoreInkPresenterHost` can't live in the WinUI (lifted composition) tree. See
   `docs/ARCHITECTURE.md#windows-ink-investigation`. Input = WinUI pointer events +
   `GetIntermediatePoints` (coalesced history, same data as `GetPointerPenInfoHistory`).
3. **Two render layers, one swap chain.** *Dry*: an offscreen `CanvasRenderTarget` with per-page GPU
   caches, re-rendered at most once per frame on `CompositionTarget.Rendering` (subscribed only while
   dirty). *Wet*: live ink drawn over a blit of the dry bitmap into one opaque `CanvasSwapChainPanel`,
   `Present(0)`-ed directly from the pointer handler. (A CanvasControl under a transparent swap chain
   showed no pages on a real Surface — don't reintroduce stacked GPU surfaces.) Caches use
   third-octave zoom buckets; vector fallback beyond 4096 px caches; incremental stroke append on
   commit; hand-off keeps a new stroke on the wet layer until the dry layer has drawn it.
4. **Raw samples are the source of truth.** Strokes store unsmoothed `InkPoint`s (page mm, pressure,
   tilt, time). Outline geometry is derived (cached, versioned by settings), so rendering improvements
   apply to old notes. Never bake smoothing into stored points.
5. **Never simulate pressure.** Pressure only from pens that report it (`HasPressure` decided per
   stroke from observed variation); otherwise nominal width.
6. **Non-zero winding fills** for stroke outlines (Win2D path builder + PDF `f`) so a single stroke's
   self-overlaps paint once — required for clean highlighters.
7. **Immutable content.** `Stroke`, `ImageObject` and the page content lists are immutable; snapshots
   for autosave/export/thumbnails are O(pages) and lock-free. Mutate only via `IDocumentCommand`s
   (undo + dirty tracking + render invalidation stay consistent).
8. **Input routing is a pure state machine** (`Core/Input/InputRouter.cs`), deterministic on event
   timestamps and fully unit-tested. Pen > touch: pen-down cancels gestures; touches that start
   while the pen is down/hovering (1 s timeout), within 250 ms of pen-up, with large contact, or
   low touch confidence are palms for their lifetime.
9. **Storage = user-visible, portable library folder** (default `Documents\NativeWrite`, relocatable).
   One self-contained `.nwnote` per note (SQLite, rollback journal so a closed note is one file,
   `Pooling=false`), title = file name, folders = real folders, `.trash` inside the library.
   Device-specific data (preferences, index cache, logs, capture inbox) lives in
   `%LocalAppData%\NativeWrite`. See `docs/FILE_FORMAT.md`.
10. **Capture companion is separate and tiny.** Captures *before* signalling the app; tracks the last
    non-shell foreground window via `SetWinEventHook`; GDI BitBlt of the DWM-composed desktop
    (PMv2 → physical pixels; protected content stays black). Delivery: PNG in inbox + named pipe
    (`PipeOptions.CurrentUserOnly`), falling back to launching `NativeWrite.exe --capture`.
    Click-triggered captures first wait for the screen to settle (`ScreenSettle`: shell flyouts,
    taskbar press, NativeWrite's own minimise animation, then `DwmFlush`); hotkey captures don't.
    Optional floating capture button (`FloatingButton`: layered, topmost, `WS_EX_NOACTIVATE`,
    `WDA_EXCLUDEFROMCAPTURE`) works over full-screen slide shows; state in `capture-button.txt`.
11. **Only documented Windows APIs.** No Explorer injection or unsupported taskbar hacks. Taskbar
    presence = pinnable Start-menu shortcut for `NativeWriteCapture.exe` + tray icon.

12. **One ink engine for every document kind.** PDFs and presentations open as annotation layers
    (`NoteDocument.CreateAnnotationLayer`, `Page.ExternalBackground`, `IPageBackgroundProvider`);
    never build a second ink path. Slide ink is keyed by slide **id**, in slide mm.
13. **DeckCraft stays unmodified.** Only `native/nwdeck` (C ABI, `abi_version`) talks to it; update by
    changing the pinned rev (`docs/DECKCRAFT.md`). Keep attribution in `THIRD-PARTY-NOTICES.md`.
14. **Providers, not hard dependencies.** Slide-show order PowerPoint → built in → DeckCraft app →
    LibreOffice → OpenOffice with fallback (`ProviderSelector`); only documented automation
    (COM object model, `--control`, `--show`). Engines load lazily: a PDF never loads nwdeck, a deck
    never loads PDFium.
15. **PDF safety.** No JavaScript (non-V8 PDFium, no JS platform), no launch actions, external links
    only after confirmation. Ink saves as standard `/Ink` annotations (+ `/NWInk` raw samples).
    Autosave writes the open PDF in place (`PdfAutoSaver`): snapshot on the UI thread
    (`CaptureForSave`), write off-thread holding the PDFium gate for write→save→detach, never while
    stored ink is in flight, never over a file changed on disk since open/last save (ask: keep both / replace).
17. **Updates are asked for, verified and silent.** `Updater` checks `releases/latest` (public GitHub
    API) after start-up, asks (Update now / Later / Skip this version), closes documents normally,
    downloads the arch-specific setup, verifies the asset's published SHA-256 and runs it with
    `/SILENT … /RELAUNCH=1` (installer `[Code] ShouldRelaunch`). Release parsing/decisions live in
    `Core/Updates` (tested). Portable copies are sent to the release page instead.
16. **File associations by registration only** (ProgIDs, OpenWithProgids, Capabilities,
    RegisteredApplications); the default choice is the user's, via `ms-settings:defaultapps`.

## Conventions

- C# latest, nullable enabled, file-scoped namespaces. Units: **millimetres** in the document,
  **DIPs** on screen, **points** in PDF; name variables accordingly (`...Mm`, `...Dip`).
- No UI-thread I/O: file, image decode, export and asset writes run on the thread pool.
- New Win32 calls: `LibraryImport` (AOT-friendly), documented APIs only, in `Platform/Win32.cs` or
  `Capture/Native.cs`.
- Every engine behaviour change gets a test in `tests/`; every hot-path change gets a benchmark line.
- UI: white surfaces, `Theme.Workspace` grey canvas, rounded floating panels (`FloatingPanel`),
  `ToolButton` for icon buttons (sets accessible name + tooltip). Keep tool positions stable.
- Accessibility: every interactive element needs an `AutomationProperties.Name`; respect
  `Theme.ReduceMotion`.
- Commit messages: imperative summary + body explaining *why*.

## Performance constraints (see docs/PERFORMANCE.md for measurements)

- Pointer handler budget ≤ 1 ms CPU (live outline for a 1000-sample stroke ≈ 0.35–0.5 ms).
- No allocation-heavy work or I/O in `OnDryDraw`; at most 2 page re-rasterisations per frame.
- Idle: no timers or render loops running (kinetic loop subscribes to `CompositionTarget.Rendering`
  only while active; capture companion blocks in `GetMessage`).
- Targets: cold start ≤ 2 s / warm ≤ 1 s on modern Surface; 60 FPS minimum, 120 Hz where
  available; screenshot→annotation ≤ 1 s with the app running. Measure on device; log lines
  `First document frame after …` and `Screenshot ready for annotation …` record them.

## Known limitations / not yet verified on hardware

Runtime behaviour (including the PDF/Presenter UI, PowerPoint COM, the ink overlay and printing) has not been exercised on a Windows device from this repository's development
environment (Linux). The full procedure is in `docs/HARDWARE_TESTING.md`. Pen haptics, delegated
ink trails, Windows Graphics Capture and page-thumbnail virtualisation are on the roadmap. The
built-in show doesn't play media or follow hyperlinks; `.odp`/`.pptm` go to other engines
(`docs/PRESENTATIONS.md`). Docs: `docs/PDF.md`, `docs/PRESENTATIONS.md`, `docs/FILE_ASSOCIATIONS.md`.
