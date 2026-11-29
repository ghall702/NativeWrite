# NativeWrite Presenter

NativeWrite Presenter opens, edits, presents and annotates PowerPoint-compatible presentations
(`.pptx`, `.ppsx`, `.potx`, plus `.ppt`/`.pps` with partial import; `.odp` is handed to LibreOffice/OpenOffice). Editing always uses the integrated DeckCraft
engine (`docs/DECKCRAFT.md`). A slide show can be played by whichever engine reproduces the deck
most faithfully, and NativeWrite ink works with all of them.

## Modes
| Mode | What it is | Implementation |
|---|---|---|
| **Edit** | Thumbnails, slide canvas, contextual toolbar (text / shape / slide), layouts, design, animations, transitions, speaker notes | `Presenter/PresentationView.cs`, `SlideCanvas.cs`; every edit is a DeckCraft command (undoable) |
| **Present** | Full-screen show with animations and transitions; presenter view on a second display (current slide, next slide, notes, timer) | `ShowWindow.cs` (integrated engine) / `ExternalShow.cs` (other engines), `PresenterWindow.cs` |
| **Annotate** | Transparent ink layer over the live, animating slide. Strokes are stored per slide in slide millimetres. **Annotate/Interact** toggle: in Interact mode clicks go to the slide (links, media) | Integrated engine: annotation pages of an annotation-layer `NoteDocument` drawn by the normal ink pipeline (`LiveShowBackgrounds`). External engines: a layered `WM_POINTER` overlay window (`InkOverlayWindow`), click-through (`WS_EX_TRANSPARENT`) in Interact mode |

Ink drawn during a show is kept per slide **id**, so it follows slides that are reordered or
deleted. At the end of a show you can **keep** it (committed into the presentation as native ink
shapes), **save it as a PDF**, turn it into a **notebook**, or **discard** it.

## Engine selection and fallback
Default order (requirement): **PowerPoint (COM) → NativeWrite built-in (DeckCraft) → standalone
DeckCraft → LibreOffice → OpenOffice.** Settings › PDFs and presentations › *Play slide shows with*
moves one engine to the front. `ProviderSelector.StartWithFallbackAsync` tries each available engine
in turn. If none starts, the dependency guide lists the reason each one gave, with official download
links. Opening a PDF never loads any of these engines, and opening a presentation never loads PDFium.

| Engine | Detected by | Show control | Ink |
|---|---|---|---|
| Microsoft PowerPoint | `HKCR\PowerPoint.Application\CLSID`, App Paths `powerpnt.exe` | Documented COM object model: `Presentations.Open` (read-only, no window), `SlideShowSettings.Run`, `SlideShowWindow.View.Next/Previous/Exit`, `View.Slide.SlideIndex` | Overlay window over `SlideShowWindow.HWND`, following the current slide |
| NativeWrite built in | `nwdeck.dll` with ABI 1 next to the app | In process (`DeckEngine.StartShow`, frame loop) | Native ink layer, same pen engine as notebooks |
| DeckCraft app | App Paths / `%LocalAppData%\Programs\DeckCraft` | Documented `--control <port>` JSON-lines channel: `show.start {from}`, `ui.key`, `show.end` | Overlay window |
| LibreOffice Impress | `HKLM\SOFTWARE\LibreOffice\UNO\InstallPath`, default paths | Documented `soffice --show <file>`; navigation by posting arrow/Escape key messages to the show window | Overlay window; the slide counter is NativeWrite's own count (Impress doesn't report it) |
| Apache OpenOffice | `HKLM\SOFTWARE\OpenOffice\UNO\InstallPath`, default paths | `soffice -show <file>`, same as above | Overlay window |

## Compatibility matrix (integrated engine)
Feature support comes from DeckCraft at the pinned revision. "Approximated" means the effect
renders, but not frame-identically to PowerPoint. The ✅/🟡/❌ marks describe **engine
support verified by automated tests or upstream DeckCraft tests on Linux**. They have not been
checked visually on Windows hardware (see `HARDWARE_TESTING.md`).

| Feature | Open | Edit | Show (built in) | Notes |
|---|---|---|---|---|
| Text, placeholders, layouts, masters, themes | ✅ | ✅ | ✅ | Missing fonts are substituted and reported on open |
| Shapes, preset geometry, fills, lines, gradients | ✅ | ✅ | ✅ | |
| Pictures (PNG/JPEG/GIF) | ✅ | ✅ | ✅ | SVG shows its PNG fallback (DeckCraft has no SVG reader yet) |
| Tables | ✅ | ✅ | ✅ | |
| Charts incl. `chartex` types | ✅ | 🟡 | ✅ | Data-grid editing and some chart elements are partial upstream |
| SmartArt | ✅ | 🟡 | ✅ | Text pane, add/promote/demote and layout switching; deeper editing is shallow |
| Entrance/emphasis/exit/motion-path animations | ✅ | ✅ | ✅ | Parity tracked in DeckCraft `docs/animation-parity.md`; rare effects approximated |
| Slide transitions | ✅ | ✅ | ✅ | Morph approximated |
| Speaker notes | ✅ | ✅ | ✅ | Shown in presenter view |
| Hidden slides | ✅ | ✅ | ✅ | Skipped in the show |
| Audio / video | ✅ kept | 🟡 | ❌ | Kept on save but **not played by NativeWrite's built-in show** (the bridge renders frames only). The standalone DeckCraft app, PowerPoint and LibreOffice play media |
| Hyperlinks / action buttons during a show | ✅ kept | ✅ | ❌ | Not clickable in NativeWrite's built-in show yet; they work in the other engines (Interact mode) |
| Ink shapes | ✅ | ✅ | ✅ | NativeWrite annotations become ink shapes |
| `.ppt` / `.pps` / `.pot` (PowerPoint 97–2003) | 🟡 | ✅ | 🟡 | Slides, masters, text, shapes, pictures and notes import; transitions, animations, links, sounds and video do not; tables come in as groups, charts/OLE as pictures. Saving writes a new `.pptx` |
| `.pptx`, `.ppsx`, `.potx` | ✅ | ✅ | ✅ | |
| `.pptm` / `.ppsm` (macro-enabled) | ❌ | ❌ | ❌ | Not recognised by DeckCraft yet; open them in PowerPoint |
| `.odp` (OpenDocument) | ❌ | ❌ | ❌ | DeckCraft has no ODF reader. NativeWrite offers to open/present them in LibreOffice or OpenOffice (without NativeWrite ink) |
| Embedded fonts, OLE objects | 🟡 | ❌ | 🟡 | OLE shows its preview picture |
| Macros | — | — | — | Never run, by any engine NativeWrite drives |

For full fidelity of media, Morph and complex animations, keep PowerPoint first in the engine
order, which is the default.

## Security
- Presentations never run macros or embedded scripts, whichever engine plays them.
- PowerPoint is opened through COM read-only and without an editing window. NativeWrite closes the
  presentation it opened, and quits PowerPoint only if no other presentation is open in it.
- External engines are launched only when the user presses Present, and only from their
  installed location.

## Known limitations
- The integrated engine doesn't play audio/video or follow hyperlinks during a show (see the matrix).
- `.odp` files can't be edited or annotated: NativeWrite opens them in LibreOffice/OpenOffice.
- With LibreOffice/OpenOffice the slide number is inferred from NativeWrite's own navigation. If
  you navigate inside the Impress window directly, overlay ink may show on the wrong slide until
  you use NativeWrite's controls again.
- Ink drawn over external engines stays in the session's annotation layer. Use the built-in show,
  or **Keep annotations** from the editor, to commit it into the file.
- None of this has been exercised on Windows hardware yet (see `HARDWARE_TESTING.md`).
