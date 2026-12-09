# Hardware testing procedure

The development environment used to write this code is a Linux container: the Windows projects
were compiled against the official SDKs but **not run**. Everything below must be verified on real
devices before release. Record results (device, Windows build, pen model, pass/fail, notes) in a
copy of this checklist per device.

Devices: **Surface Go 2 (Core m3, 8 GB, integrated graphics) — the minimum-performance device**; Surface Pro (ARM64, Snapdragon X) with Slim Pen 2; Surface Pro / Laptop Studio (x64) with
Surface Pen; a non-Surface MPP laptop; an older x64 laptop without pen; a 65″+ interactive display
(one reporting pens as touch, one with active pen IDs); dual-monitor desktop with mixed scaling
(100 % + 150 %) and one rotated display.

Enable **Settings → Show performance overlay** (or `Ctrl+Shift+F12`) during tests.

## 1. Install
- [ ] Installer (x64 and ARM64) installs without admin; Start menu has NativeWrite and NativeWrite Capture.
- [ ] Uninstall removes the app, keeps `Documents\NativeWrite`.
- [ ] `.nwnote` double-click opens the note (association task).

## 2. First launch
- [ ] Onboarding recommends Tablet on Surface, Smartboard on ≥40″ touch display, Desktop otherwise.
- [ ] Each profile produces a distinct layout (smartboard: large bottom toolbar, 6 colours, add-page button).

## 3. Pen (Surface Pen / Slim Pen 2 / MPP)
- [ ] Ink appears under the tip during fast cursive; no gaps, no hooks at stroke start/end.
- [ ] Pressure varies width (ballpoint subtle, fountain strong); light/firm curves change feel.
- [ ] A pen without pressure (or mouse) draws constant width.
- [ ] Tilt does not distort strokes; hover shows no stray ink.
- [ ] Eraser end erases (stroke or area per eraser setting) without changing the selected tool.
- [ ] Barrel button: default erases while held; Settings can switch to lasso / nothing.
- [ ] Highlighter overlapping itself in one stroke shows no darker patches.
- [ ] 120 Hz display: overlay frame interval ≈ 8.3 ms while scrolling.

## 4. Pen + touch separation (most important)
- [ ] Write with the palm resting on the screen: no scrolling, no stray marks.
- [ ] Lift the pen, immediately one-finger scroll: page scrolls (≤ 250 ms after pen-up is ignored by design).
- [ ] Two-finger pinch zooms around the fingers; two-finger drag pans.
- [ ] Touch the screen with a finger while writing: writing unaffected.
- [ ] Start a finger scroll, then put the pen down: scrolling stops, ink starts.
- [ ] Finger tap on toolbar buttons works while the pen hovers elsewhere.
- [ ] Finger-drawing mode: one finger draws, two fingers navigate; quick second finger cancels the stroke.

## 5. Document
- [ ] New note = A4 portrait; writing near the bottom of the last page adds a page.
- [ ] Vertical / horizontal / 2-page scrolling; portrait/landscape; infinite page grows.
- [ ] Note style: templates render as thumbnails show; apply to this/all/new pages; covers.
- [ ] Page settings colours (incl. black paper → light template lines).
- [ ] Pages overview: navigate, insert, duplicate, delete, reorder (drag + menu).
- [ ] Lasso: select, move, resize, copy/cut/paste, duplicate, delete; undo/redo each.
- [ ] Zoom to 800 %: strokes stay sharp (vector fallback); zoom out to 20 %: smooth.

## 6. Capture
- [ ] Pin "NativeWrite Capture" to the taskbar; open a browser full-screen on monitor 2; click the pin → captures monitor 2 (the active app's display), not the taskbar's monitor contents.
- [ ] Same with NativeWrite closed (cold start) and with tray running.
- [ ] Hotkey (default Ctrl+Alt+S) captures the active display; tray right-click: window/region/all.
- [ ] Region selection with mouse, finger and pen; Esc cancels.
- [ ] Mixed DPI (100 %/150 %) and rotated monitor: full native resolution, correct region.
- [ ] DRM video / windows excluded from capture appear black (expected).
- [ ] Screenshot opens in a new note, locked, scaled to fit, last pen selected, ready in ≤ 1 s
      (check log line `Screenshot ready for annotation`).
- [ ] "Current note" destination and "page shaped like screenshot" layout.

## 7. Library and portability
- [ ] Folders, search, rename, duplicate, move, delete → trash → restore.
- [ ] Explorer shows each note with correct created/modified dates.
- [ ] Settings → Move library to another drive; reopen; all notes present.
- [ ] Copy the library to a second PC, "Use a different folder…": notes, folders, dates intact.

## 7a. Capture timing and floating button
- [ ] Click the pinned taskbar shortcut 10× over different apps: no taskbar flyout, pressed button or NativeWrite window in any screenshot.
- [ ] Tray icon inside the hidden-icons (^) flyout: the flyout is not in the screenshot.
- [ ] Screenshot button inside NativeWrite: the app's minimise animation is not in the screenshot.
- [ ] Settings › Floating capture button on: button appears at the right edge; drag it (pen, touch, mouse); position survives a restart.
- [ ] PowerPoint full-screen slide show: the button stays on top; tapping it captures the slide without ending the show's keyboard focus; the button is not in the screenshot.
- [ ] Mixed-DPI monitors: dragging the button to the other display resizes it crisply.

## 7b. Screenshot muncher
- [ ] Settings › Screenshot muncher on: taskbar, tray, floating button and hotkey captures play the chomp (~1 s) with sound; NativeWrite opens underneath with the screenshot.
- [ ] The monster is never in the screenshot; each of the 5 colours looks right (Preview button).
- [ ] Smooth on a Surface Go 2 (no visible stutter); skipped when Windows animation effects are off; sound off works.

## 7c. In-app updates
- [ ] With an older version installed, opening NativeWrite asks "Update available" a few seconds after start.
- [ ] *Update now*: open documents are saved/closed, the download shows progress, the installer runs silently and NativeWrite reopens on the newer version with the last note.
- [ ] *Skip this version* stops asking for that version; Settings › About › *Check for updates now* still offers it.
- [ ] All-users install: Windows asks for permission; update completes.
- [ ] Offline: no message at start-up; *Check now* reports it couldn't reach GitHub.

## 8. Crash recovery
- [ ] While writing, kill `NativeWrite.exe` in Task Manager; relaunch → same note reopens with
      "recovered" notice; at most the last ~2 s of ink missing.
- [ ] Pull power during autosave (laptop): note opens (SQLite rollback), no corruption.

## 9. Export
- [ ] PDF: A4 pages are 210 × 297 mm in Acrobat's document properties; ink is vector (zoom 6400 %);
      templates, images, colours, highlighter transparency match the screen.
- [ ] PNG page export at 300 DPI.

## 10. Smartboard
- [ ] 55–86″: controls reachable standing; toolbar at bottom; teaching mode (F11) full-screen.
- [ ] Board pens reporting as touch draw (finger-drawing enabled by profile); palms (large contacts) ignored.
- [ ] 4K: text/icons crisp, no blurry page caches after zoom settles.

## 11. Performance
- [ ] Startup: log `First document frame after` ≤ 2000 ms cold, ≤ 1000 ms warm on Surface.
- [ ] 300-page note scrolls smoothly; memory stable (overlay working set) after scrolling end-to-end.
- [ ] Idle CPU 0 % (Task Manager) for app and companion.
- [ ] End-to-end pen latency: 240 fps phone camera, count frames between tip motion and ink; compare
      with Windows Ink in another app as a baseline.

## 11a. Surface Go 2 minimum-performance pass
- [ ] Cold start ≤ 2.5 s, notebook open ≤ 1 s, PDF first page ≤ 700 ms, presentation open ≤ 1.5 s.
- [ ] 300-page PDF and 60-slide deck scroll at ≥ 50 FPS (overlay) with page caches settled.
- [ ] Built-in slide show holds 60 FPS on the internal 1920×1280 display during transitions (CPU renderer); note any drops.
- [ ] Ink latency feels identical in notebooks, PDFs and show annotation.
- [ ] Memory: 8 GB device stays responsive with a notebook, two PDFs and a presentation open.

## 12. NativeWrite PDF
- [ ] Double-click a PDF (after choosing NativeWrite in Default apps): first page visible ≤ 500 ms with the app running.
- [ ] 500+ page PDF: scroll end to end, thumbnails fill in, memory stays bounded (overlay working set).
- [ ] Pen writes on the page immediately; palm rejection as in notebooks; touch scrolls/zooms.
- [ ] Save → open the same file in Edge and Acrobat Reader: ink visible and printable; reopen in NativeWrite: ink editable (erase/lasso).
- [ ] Highlight / underline / strike-through selected text; visible in Edge/Acrobat.
- [ ] Password-protected PDF prompts; wrong password re-prompts.
- [ ] Opening a PDF asks Edit / Work on a copy; the copy appears next to the master (OneDrive) and the master's modified date never changes; "Remember for this PDF" skips the question next time.
- [ ] Autosave: open a worksheet in OneDrive, write, wait for *Saved to PDF*, close without being asked; on a second PC the synced PDF shows the ink (Edge and NativeWrite).
- [ ] Autosave conflict: edit the same OneDrive PDF on PC 2 while open on PC 1, then write on PC 1 → "changed somewhere else" dialog; *Keep both* creates a dated copy; *Replace* overwrites.
- [ ] Read-only PDF (or a protected folder): status says read-only, nothing is written, *Save as…* works.
- [ ] PDF with JavaScript (e.g. alert on open) does nothing; link to https asks before opening; `/Launch` action ignored.
- [ ] Print to a real printer and to "Microsoft Print to PDF": sizes correct, ink included.
- [ ] Two PDFs open in two windows; capture while a PDF is open opens a new annotation window and leaves the PDF untouched.

## 13. NativeWrite Presenter
- [ ] Open a real-world `.pptx` (corporate template, charts, SmartArt, pictures) — compare each slide with PowerPoint; note differences in `docs/PRESENTATIONS.md`.
- [ ] Edit text, move/resize shapes with pen, touch and mouse; undo/redo; save; reopen in PowerPoint.
- [ ] **PowerPoint installed**: Present → PowerPoint show starts on the right display, animations/video play, overlay ink follows slides; Annotate/Interact toggle lets clicks reach video controls; End returns to NativeWrite.
- [ ] **PowerPoint not installed**: built-in show; transitions/animations smooth at 60/120 Hz; ink on the live slide stays put during animations; per-slide ink returns when going back.
- [ ] LibreOffice installed, PowerPoint not, engine set to LibreOffice: show starts, overlay aligns with the slide (letterboxing), arrows navigate.
- [ ] Two displays: show on the projector, presenter view (current/next/notes/timer) on the laptop; writing in presenter view appears on the projector.
- [ ] Keep annotations → reopen in PowerPoint: ink shapes on the right slides.
- [ ] Capture during editing adds the screenshot as a new slide.
- [ ] `.odp` offers LibreOffice/OpenOffice; no engine installed → guidance screen with download links.

## 14. File associations
- [ ] After install, "Open with" lists NativeWrite for .pdf/.pptx; the existing default (Edge/PowerPoint) is unchanged.
- [ ] Settings › "Make NativeWrite my default PDF viewer" opens NativeWrite's page in Default apps (Windows 11) or the Default apps list (Windows 10).
- [ ] Uninstall removes NativeWrite from "Open with" and Default apps; the previous default still works.

## Results so far

| Area | Status |
|---|---|
| First run on a Surface (2026-11-30, user report) | Pen input and live ink worked; capture, library thumbnails and page overview showed the ink. **Bug:** the page layer never appeared — committed strokes vanished and the canvas stayed white. Fixed by composing pages and live ink into one opaque swap chain (`InkCanvasHost`). **Confirmed working on the Surface with v0.1.10 (2026-12-01, user report).** The full §3/§11 checklists are still to run. A stray "Ctrl+Z" accelerator tooltip over the page was also removed. |
| Capture from the taskbar (2026-12-01, user report) | Sometimes captured the shell/app UI mid-animation ("weird overlay"). Captures now wait for the screen to settle; floating button added. **Re-test §7a.** |
| Deep zoom on PDFs (2026-12-09, user report after 2 weeks' use) | Zooming far in sometimes turned the whole screen white until zooming out/in again. Cause: every pinch frame queued a render that was never cancelled (the wanted one waited behind them), finished tiles evicted the stand-in previews, and cancelled requests stayed marked as requested. Fixed (stale renders cancelled and forgotten, separate tile cache, preview first). **Re-test §12 deep zoom.** |
| Everything else | **Not yet run on hardware.** Engine behaviour is covered by automated tests on Linux (PDF ink round-trip, markup, rotation, flatten, progressive open; PPTX edit/save/reopen, show, ink commit). The Windows UI, COM automation, overlay window and printing have only been compiled. |
