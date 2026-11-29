# Hardware testing procedure

The development environment used to write this code is a Linux container: the Windows projects
were compiled against the official SDKs but **not run**. Everything below must be verified on real
devices before release. Record results (device, Windows build, pen model, pass/fail, notes) in a
copy of this checklist per device.

Devices: Surface Pro (ARM64, Snapdragon X) with Slim Pen 2; Surface Pro / Laptop Studio (x64) with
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
