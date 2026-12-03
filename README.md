<div align="center">

<img src="docs/images/banner.png" alt="NativeWrite — natural handwriting for Windows" width="100%">

<br>

[![Windows build](https://github.com/ghall702/NativeWrite/actions/workflows/windows.yml/badge.svg)](https://github.com/ghall702/NativeWrite/actions/workflows/windows.yml)
[![Engine check](https://github.com/ghall702/NativeWrite/actions/workflows/linux-check.yml/badge.svg)](https://github.com/ghall702/NativeWrite/actions/workflows/linux-check.yml)
![Platform](https://img.shields.io/badge/Windows%2010%20%7C%2011-x64%20%C2%B7%20ARM64-2F62F0?logo=windows11&logoColor=white)
![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)
![WinUI](https://img.shields.io/badge/UI-WinUI%203%20%2B%20Win2D-1A1A1C)

**A fast, native note-taking, PDF and presentation app built for the pen.**<br>
The clean, tablet-first feel of Samsung Notes — on Microsoft Surface, pen tablets, classroom smartboards and desktops.

[**Download**](#-download) · [Features](#-features) · [How it works](#-how-it-works) · [Build](#-build-from-source) · [Docs](#-documentation)

</div>

---

> [!NOTE]
> **Early development.** The images below are rendered by NativeWrite's own ink engine, template
> engine and PDF exporter (they are real output, not mockups). Screenshots of the app window will be
> added once on-device testing on Surface hardware is complete — see the [testing checklist](docs/HARDWARE_TESTING.md).

## ✨ Features

<table>
<tr>
<td width="55%"><img src="docs/images/notes.png" alt="Handwritten lecture notes rendered by NativeWrite"></td>
<td>

### ✍️ Writing that feels like paper
- Pressure-sensitive **vector ink**, drawn right under the pen tip on a low-latency GPU layer
- **Rest your palm, scroll with your fingers** — pen writes, one finger scrolls, two fingers zoom. No mode switching
- Eraser end of the pen erases; the side button is configurable
- Pressure is never faked on devices that don't report it
- Strokes stay razor-sharp at any zoom, and in exported PDFs

</td>
</tr>
<tr>
<td>

### 🖊️ The tools you expect
Ballpoint, fountain pen, pencil, marker and highlighter — each with its own pressure response, colours,
thickness presets and favourites. Stroke and area erasers, lasso to **move, resize, copy and delete**,
and unlimited-feeling undo/redo.

Highlighters are filled as one shape, so crossing over your own stroke **never leaves darker patches**.

</td>
<td><img src="docs/images/pens.png" alt="Ballpoint, fountain pen, pencil, marker and highlighter"></td>
</tr>
</table>

### 📄 Real paper, your way
Genuine **A4 pages** (portrait or landscape, individual or infinite), vertical, horizontal or two-page
scrolling, eight paper colours plus custom — and 21 templates and 4 covers in a Samsung Notes-style
**Note style** panel.

<img src="docs/images/templates.png" alt="All built-in templates and covers">

<table>
<tr>
<td width="50%">

### 🎨 Any paper colour
Template lines adapt automatically, so dotted, lined and squared paper stay subtle even on black.

<img src="docs/images/papers.png" alt="The same note on white, cream, pale blue and black paper">

</td>
<td>

### 🧑‍🏫 Made for classrooms
A dedicated **smartboard layout**: large controls on a bottom toolbar, big undo/redo, quick colours and
pages, full-screen **teaching mode**, and drawing with fingers or board pens that report as touch.
Optimised for 55″–86″ 4K displays.

<img src="docs/images/smartboard.png" alt="Maths lesson on a landscape page">

</td>
</tr>
</table>

### 📸 One-click screen capture
Pin **NativeWrite Capture** to your taskbar. Looking at a webpage, slide or PDF? **Click it once** — the
screen is captured *before* NativeWrite comes forward, then it opens in a note, locked in place, with your
pen ready. Also: active window, region, all displays, a tray menu and a global shortcut (`Ctrl+Alt+S`).
Multi-monitor and mixed-DPI aware, local-only, and protected content stays protected.
Turn on the **floating capture button** (Settings › Screen capture) to capture with the pen even over a full-screen PowerPoint slide show. The button never shows up in your screenshots.
For fun, turn on the **screenshot muncher**: a little monster (blue, green, pink, purple or orange) chomps the screen as it's captured.

### 💾 Your notes are just files
Every note is **one portable `.nwnote` file** — pages, ink, screenshots, thumbnail and its created/edited
dates — saved in `Documents\NativeWrite` or any folder you choose. Folders are real folders. Copy the
library to a new PC or a USB stick and pick it in Settings: everything comes with you. Saving is
automatic, incremental and crash-safe. No account, no cloud, no internet required.

### 📤 Export
**PDF** with true A4 dimensions and vector handwriting, **PNG** pages at 300 DPI, or a copy of the
editable `.nwnote`.

### 📑 NativeWrite PDF
Open PDFs instantly (the first page shows while the rest loads), then write on them with the same pen as your notes.
Highlight text, search, use the outline and thumbnails, print, and keep several PDFs open at once. Ink saves as
**standard PDF annotations**, so Edge and Acrobat show it too. Embedded JavaScript and launch actions
never run. [More →](docs/PDF.md)

### 🎞️ NativeWrite Presenter
Open, edit and present PowerPoint decks with the built-in [DeckCraft](https://github.com/storytold/deckcraft)
engine, with no Office required. You can also present through **PowerPoint**, DeckCraft or LibreOffice when
they're installed. Write on the live, animating slide in **Annotate** mode, or switch to **Interact** to click
through. Presenter view goes on your second screen. Ink is kept per slide and can be saved into the deck,
a PDF or a notebook. [More →](docs/PRESENTATIONS.md)

## 📥 Download

Download the installer from [**Releases**](https://github.com/ghall702/NativeWrite/releases/latest).
Every successful Windows build publishes one:

| Your device | Download |
|---|---|
| Surface Pro / Laptop with **Snapdragon** (Windows on ARM) | `NativeWrite-<version>-arm64-setup.exe` |
| **Intel or AMD** PC, older Surface devices (e.g. Surface Go 2) | `NativeWrite-<version>-x64-setup.exe` |
| No installer, just unzip and run | `NativeWrite-<version>-<arch>-portable.zip` |

Installs per-user without admin rights. From 0.1.15 on, NativeWrite checks for new versions when it opens and asks before updating itself. Not yet code-signed, so SmartScreen may ask you to confirm.
Uninstalling never touches your notes.

**PDFs and presentations:** NativeWrite appears in *Open with*. To make it your PDF viewer,
use Settings › *Make NativeWrite my default PDF viewer*. Windows asks you to confirm, and nothing
is changed behind your back ([details](docs/FILE_ASSOCIATIONS.md)).

**First steps:** pick your device type → write with the pen → pin *NativeWrite Capture* from the Start
menu to the taskbar.

## 🧠 How it works

```mermaid
flowchart LR
    subgraph Input
        P[Pen · touch · mouse<br/>WinUI pointer events +<br/>coalesced samples]
    end
    subgraph Engine["NativeWrite.Core (any OS, unit-tested)"]
        R[Input router<br/>palm rejection]
        G[Stroke geometry<br/>pressure → outline]
        D[Document model<br/>immutable pages · undo]
    end
    subgraph Render["GPU (Win2D)"]
        W[Wet layer<br/>swap chain, presented<br/>from the pen event]
        Y[Dry layer<br/>cached pages,<br/>viewport culling]
    end
    subgraph Disk
        N[(.nwnote<br/>incremental,<br/>crash-safe)]
        F[PDF / PNG]
    end
    C[NativeWrite Capture<br/>tray · taskbar] -- named pipe --> D
    P --> R --> G --> W
    G --> D --> Y
    D -- background autosave --> N
    D --> F
```

<details>
<summary><b>Performance numbers</b></summary>

Measured with `bench/NativeWrite.Benchmarks` (CPU-side; on-device GPU and latency figures to follow):

| | |
|---|---|
| Live ink outline, 1000-sample stroke | ≈ 0.4 ms |
| Input routing per pen event | 0.1 µs |
| Background autosave after a stroke (200-page note) | 11.5 ms |
| Open a 200-page, 20 000-stroke note | 131 ms |
| Export it to PDF (vector) | 1.7 s |

Targets: cold start ≤ 2 s, 60–120 FPS, screenshot → annotation ≤ 1 s. Details in [docs/PERFORMANCE.md](docs/PERFORMANCE.md).
</details>

<details>
<summary><b>Keyboard shortcuts</b></summary>

| Action | Keys |
|---|---|
| Undo / Redo | `Ctrl+Z` / `Ctrl+Y` |
| Pen / Highlighter / Eraser / Lasso | `P` / `H` / `E` / `L` |
| Copy / Cut / Paste / Duplicate / Delete | `Ctrl+C` / `Ctrl+X` / `Ctrl+V` / `Ctrl+D` / `Del` |
| Zoom in / out / fit width / fit page | `Ctrl+=` / `Ctrl+-` / `Ctrl+0` / `Ctrl+1` |
| Next / previous page · add page | `PgDn` / `PgUp` · `Ctrl+Enter` |
| Teaching mode | `F11` (`Esc` to exit) |
| Export PDF | `Ctrl+E` |
| Capture screen | `Ctrl+Shift+S` in the app · `Ctrl+Alt+S` anywhere |
| New note (library) | `Ctrl+N` |
| Performance overlay | `Ctrl+Shift+F12` |
</details>

## 🛠 Build from source

<details>
<summary>Windows (full app + installers)</summary>

Requirements: Windows 10 2004+ / 11, .NET 10 SDK, Visual Studio 2022 Build Tools (Windows App SDK
components, MSVC for Rust), [Rust](https://rustup.rs) (builds the presentation engine), Inno Setup 6.

```powershell
./build.ps1                          # tests, x64 + ARM64 publish, installers → installer/Output
./build.ps1 -Arch arm64 -SkipInstaller
dotnet run --project src/NativeWrite.App -p:Platform=x64
```
</details>

<details>
<summary>Any OS (engine, tests, benchmarks, compile-check)</summary>

```bash
cargo build --release --manifest-path native/nwdeck/Cargo.toml   # presentation engine
dotnet test tests/NativeWrite.Tests
dotnet run -c Release --project bench/NativeWrite.Benchmarks
dotnet build src/NativeWrite.App          # compiles the WinUI app against the real SDK
tools/render-showcase.sh                  # regenerates the README images from the engine
```
</details>

## 📚 Documentation

| | |
|---|---|
| [CLAUDE.md](CLAUDE.md) | Architecture decisions, conventions, performance constraints |
| [Architecture](docs/ARCHITECTURE.md) | Modules, Windows Ink investigation, rendering & latency path |
| [File format](docs/FILE_FORMAT.md) | Library layout and the `.nwnote` format |
| [Performance](docs/PERFORMANCE.md) | Targets, techniques, benchmark results |
| [Hardware testing](docs/HARDWARE_TESTING.md) | On-device test procedure (Surface, smartboards, multi-monitor) |
| [NativeWrite PDF](docs/PDF.md) | PDF features, ink storage, security defaults |
| [NativeWrite Presenter](docs/PRESENTATIONS.md) | Modes, engines and fallback, compatibility matrix, limitations |
| [DeckCraft integration](docs/DECKCRAFT.md) | The engine bridge, pinned upstream, how to update |
| [File associations](docs/FILE_ASSOCIATIONS.md) | What the installer registers and how defaults are chosen |
| [Third-party notices](THIRD-PARTY-NOTICES.md) | DeckCraft, PDFStudio, PDFium and other licences |
| [Roadmap](docs/ROADMAP.md) | What's done and what's next |

<div align="center">
<sub>Built natively for Windows with C#, WinUI 3 and Win2D — no web views, no Electron.</sub>
</div>
