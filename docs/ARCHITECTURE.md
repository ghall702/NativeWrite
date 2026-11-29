# Architecture

```
                 ┌──────────────────────── NativeWrite.App (WinUI 3) ───────────────────────┐
 pen/touch/mouse │ InkCanvasHost ──PointerInputEvent──► InputRouter (Core) ──► EditorController │
  (WinUI events) │   │  wet: CanvasSwapChainPanel ◄── DrawWet (live strokes, lasso, selection)  │
                 │   │  dry: CanvasControl ◄── DocumentRenderer (page caches) ◄── PagePainter   │
                 │   ▼                                                         │                │
                 │ EditorView / panels / library / settings        IDocumentCommand + UndoManager│
                 └───────────────────────────────────────────────────────────┼────────────────┘
                                                                              ▼
            NoteDocument (immutable page content) ──snapshot──► AutoSaver ──► NoteFile (.nwnote)
                                                      └──────► PdfExporter / PNG export
 NativeWrite Capture (Win32) ── PNG to inbox + named pipe ──► IpcServer ──► CaptureImporter
```

## Unified documents: notebooks, PDFs and presentations

One app, three document kinds, **one ink engine**. A PDF or a presentation is opened as an
*annotation layer*: a `NoteDocument` (`NoteDocument.CreateAnnotationLayer`) whose pages carry
`Page.ExternalBackground` (`"pdf:{key}"`, `"slide:{id}"`) and `PageSettings.AutoAddPages = false`.
The editor, input router, wet/dry rendering, tools, lasso and undo are therefore exactly the
notebook ones. Only the page background differs, drawn by an `IPageBackgroundProvider`.

```
 MainWindow ── DocumentTypes.Detect (by content) ──┬─ Notebook ──► EditorView(EditorSession(NoteDocument, NoteFile))
   (one per window; AppServices shares prefs,      ├─ PDF ───────► PdfView ─ EditorController(layer) ─ PdfPageBackgrounds
    library and the IPC server)                    │                 └ PdfSession (NativeWrite.Pdf: PDFium, RenderScheduler,
                                                   │                   BitmapCache, InkAnnotationStore /Ink ⇄ layer)
                                                   └─ Presentation ► PresentationView ─ SlideCanvas (edit, DeckEngine)
                                                                       ├ ShowWindow (built-in show, LiveShowBackgrounds + layer ink)
                                                                       ├ PresenterWindow (second display)
                                                                       └ ExternalShow (PowerPoint COM / DeckCraft app / Impress
                                                                         + InkOverlayWindow, layered WM_POINTER)
 SlideAnnotations: layer pages keyed by slide id (survive reorder) ─► commit (DeckCraft ink shapes) / PDF / notebook
```

| Concern | Where |
|---|---|
| Document kind detection | `Core/Document/DocumentTypes.cs` |
| PDF engine (vendored PDFStudio core) | `src/NativeWrite.Pdf/Vendor`, `PdfSession.cs`, `Annotations/InkAnnotationStore.cs` |
| PDF UI, printing, conversion | `App/Pdf/*` |
| Presentation engine bridge | `native/nwdeck` (Rust C ABI over DeckCraft), `src/NativeWrite.Present/Engine` |
| Providers, fallback | `Present/Providers/PresentationProviders.cs`, `App/Presenter/ProviderDetection.cs`, `ExternalShow.cs` |
| Per-slide annotations | `Present/Annotations/SlideAnnotations.cs` |
| Multi-window | `App/Shell/AppServices.cs` |

**Lazy loading.** PDFium loads on the first PDF opened, and `nwdeck` on the first presentation
(`NativeLibrary` resolver). PowerPoint, DeckCraft and Impress start only when the user presents,
so nothing presentation-related is touched while reading a PDF, and the reverse also holds.
Device profiles (tablet / smartboard / desktop, handedness, toolbar scale and placement) apply to
all three views.

## Modules (requirement §16)

| Responsibility | Where |
|---|---|
| Application shell and UI | `App/Shell`, `App/Editor/EditorView.cs`, `App/Library`, `App/Onboarding`, `App/Settings` |
| Device profiles | `Core/Profiles/DeviceProfile.cs` (+ `App/Platform/HardwareDetector.cs`) |
| Input routing | `Core/Input/InputRouter.cs` |
| Pen and touch handling | `App/Editor/InkCanvasHost.cs` (WinUI pointer → `PointerInputEvent`) |
| Ink rendering | `Core/Ink/StrokeGeometryBuilder.cs`, `App/Rendering/StrokeRenderer.cs`, wet layer in `InkCanvasHost` |
| Document engine | `Core/Document/*` |
| Page layout engine | `Core/Layout/PageLayout.cs`, `Core/Layout/Viewport.cs` |
| Template engine | `Core/Templates/*` (shared by GPU, PDF and thumbnails via `ITemplateCanvas`) |
| Selection and object manipulation | `EditorController` (lasso, move/scale, crop, lock, clipboard), `Core/Ink/InkHitTesting.cs` |
| Local storage | `Storage/*` |
| Screenshot capture | `Capture/CaptureEngine.cs`, `Capture/RegionSelector.cs` |
| Taskbar companion | `Capture/TrayHost.cs`, `Capture/Program.cs` |
| Export engine | `Export/*`, `App/Services/ExportService.cs` |
| Performance diagnostics | `Core/Diagnostics/PerfStats.cs`, `App/Services/PerfOverlay.cs`, `bench/` |

## Windows Ink investigation

Requirement §2 asked to evaluate Windows Ink, InkPresenter, WM_POINTER, GetPointerPenInfo(History),
PointerPointProperties and composition APIs for WinUI 3 before choosing. Findings:

| Option | Status in WinUI 3 (Windows App SDK 1.8) | Decision |
|---|---|---|
| `InkCanvas` / `InkToolbar` | UWP-only (`Windows.UI.Xaml.Controls`); no WinUI 3 equivalent ships in WinAppSDK 1.8. | Not usable. |
| `InkPresenter` (Windows.UI.Input.Inking) | Obtained from a UWP `InkCanvas`, or via `CoreInkPresenterHost` which hosts it in a *system* `Windows.UI.Composition.ContainerVisual`. WinUI 3 renders with the lifted `Microsoft.UI.Composition`; the two visual trees cannot be mixed in one HWND. Would need a separate child HWND/island with airspace issues and no access to our document model. | Rejected for v1. |
| WinUI `PointerRoutedEventArgs` + `Microsoft.UI.Input.PointerPoint` | Exposes pressure, X/Y tilt, `IsEraser`, `IsInverted`, `IsBarrelButtonPressed`, `IsInRange`, `ContactRect`, `TouchConfidence`, µs timestamps and **`GetIntermediatePoints`** (all coalesced digitiser samples since the last event). WinUI itself is driven by `WM_POINTER`. | **Chosen.** |
| `WM_POINTER` + `GetPointerPenInfoHistory` directly | Same data as above; would require subclassing WinUI's input-site HWND. No additional information beyond what `GetIntermediatePoints` returns. | Kept as fallback if profiling shows dropped samples. |
| Win2D `CanvasSwapChainPanel` | Full GPU control, present on demand from the input handler. | **Chosen** for the wet layer. |
| DirectComposition *delegated ink trail* (`IDCompositionInkTrailDevice`) | Lets the compositor draw predicted ink ahead of the app (used by Chromium). Requires a DirectComposition visual tree we own (native interop component). | **Roadmap**: native C++ component, adopt if on-device latency measurements justify it. |
| Pen haptics (Windows 11, `PenDevice` + `SimpleHapticsController`) | Documented for supported pens (Slim Pen 2). | **Roadmap** (subtle feedback on lasso/snap). |

All WinUI/Win2D APIs used were verified by compiling against the official reference assemblies
(WinAppSDK 1.8.260921001, Win2D 1.3.2); runtime behaviour must be verified on hardware
(`docs/HARDWARE_TESTING.md`).

### Latency path

pointer event (UI thread) → normalise + intermediate points → router (0.1 µs) → controller appends
page-space samples → live outline rebuild (≤0.5 ms for 1000 samples) → wet swap chain draw →
`Present(0)`. No XAML layout pass or frame wait is involved. Further reductions: input on a
background thread (`InputPointerSource`) and delegated ink trails.

### Smoothing

Stored samples are raw. Display geometry applies: dedupe (0.02 mm) → *centred* moving average
(symmetric window, so no lag at the pen tip) → Catmull-Rom interpolation (≤0.3 mm segments) →
per-sample width (pressure curve × tool behaviour × tapers × nib angle) → offset curves with round
joins/caps → linear-time simplification (6 µm tolerance) for committed strokes.

## Page model

Pages have physical sizes in mm (A4 210×297) independent of DPI/zoom. `PageLayout` positions pages
in world-mm for vertical, horizontal and two-page-spread scrolling; `Viewport` maps world-mm to DIPs
(zoom 1 = physical size at 96 DPI-normalised scale) and anchors pinch zoom at the focal point.
Infinite mode is one page whose height grows by 150 mm when writing reaches its last 80 mm.

## Persistence

See `FILE_FORMAT.md`. Autosave: change → debounce 1.2 s (max 5 s) → snapshot on UI thread (O(pages))
→ background encode only dirty pages → one SQLite transaction → mirror Explorer created/modified
times. A crash loses at most the last few seconds; an interrupted write is rolled back by SQLite.
Session restore: the open note path is stored; an unclean shutdown flag triggers a "recovered" notice.

## Synchronisation readiness

Notes, pages, strokes and images have GUIDs; pages carry revisions and modified timestamps; the
library is plain files. A future sync engine can diff per page (or per stroke id) without changing
the document engine, and the folder already works with OneDrive/USB-style copying when notes are
closed.
