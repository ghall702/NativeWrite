# NativeWrite

A fast, native Windows handwriting and note-taking app for Microsoft Surface, pen tablets,
classroom smartboards and desktops — with the clean, tablet-first feel of Samsung Notes.

- **Natural pen writing**: pressure-sensitive vector ink drawn under the pen tip, palm rejection,
  fingers scroll and zoom while the pen writes — no mode switching.
- **Real paper**: A4 pages (portrait/landscape, individual or infinite), 21 templates plus covers,
  paper colours, vertical / horizontal / two-page scrolling.
- **Samsung Notes-style tools**: pens (ballpoint, fountain, pencil, marker), highlighter, stroke and
  area erasers, lasso move/resize/copy, colours, thickness presets, favourites, undo/redo.
- **One-click screen capture**: pin *NativeWrite Capture* to the taskbar, click it while viewing
  anything, and the screenshot opens in a note ready to write on.
- **Your notes are files**: every note is one portable `.nwnote` file (with created/edited dates) in
  `Documents\NativeWrite` — or any folder you choose. Copy the folder to take everything with you.
- **Export** to PDF (true A4, vector ink) and PNG.
- Built for **x64 and ARM64** (Surface Pro with Snapdragon), WinUI 3 + Win2D, no web views.

## Install

Download the installer for your device (`x64` for Intel/AMD, `arm64` for Snapdragon) from the
latest *Windows build* workflow run artifacts, or build it yourself (below). The app is not yet
code-signed, so Windows SmartScreen may ask you to confirm.

## Build

Requirements: Windows 10 2004+ / Windows 11, .NET 10 SDK, Visual Studio 2022 Build Tools with the
Windows App SDK / Windows 10 SDK components, Inno Setup 6 for installers.

```powershell
./build.ps1                       # tests, x64 + ARM64 publish, installers in installer/Output
./build.ps1 -Arch arm64 -SkipInstaller
dotnet run --project src/NativeWrite.App -p:Platform=x64      # run from source
```

The engine libraries, tests and benchmarks also build on Linux/macOS (`dotnet test`).

## Documentation

- [CLAUDE.md](CLAUDE.md) — architecture decisions, conventions, performance constraints
- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) — modules, Windows Ink investigation, rendering/latency path
- [docs/FILE_FORMAT.md](docs/FILE_FORMAT.md) — library layout and the `.nwnote` format
- [docs/PERFORMANCE.md](docs/PERFORMANCE.md) — targets, techniques, benchmark results
- [docs/HARDWARE_TESTING.md](docs/HARDWARE_TESTING.md) — on-device test procedure
- [docs/ROADMAP.md](docs/ROADMAP.md) — status and next steps

## Keyboard shortcuts

| Action | Keys |
|---|---|
| Undo / Redo | Ctrl+Z / Ctrl+Y (Ctrl+Shift+Z) |
| Pen / Highlighter / Eraser / Lasso | P / H / E / L |
| Copy / Cut / Paste / Duplicate / Delete selection | Ctrl+C / Ctrl+X / Ctrl+V / Ctrl+D / Del |
| Zoom in / out / fit width / fit page | Ctrl+= / Ctrl+- / Ctrl+0 / Ctrl+1 |
| Next / previous page, add page | PgDn / PgUp, Ctrl+Enter |
| Teaching mode (full screen) | F11 (Esc to exit) |
| Export PDF | Ctrl+E |
| Capture screen | Ctrl+Shift+S in the app, Ctrl+Alt+S anywhere (tray) |
| New note (library) | Ctrl+N |
| Performance overlay | Ctrl+Shift+F12 |
