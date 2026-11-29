# Performance

## Targets (requirement §13)

| Target | How it is measured |
|---|---|
| Cold start ≤ ~2 s, warm ≤ ~1 s (modern Surface) | Log line `First document frame after N ms` (process start → first dry frame) in `%LocalAppData%\NativeWrite\Logs` |
| Immediate toolbar response | Manual; no work on the UI thread beyond state changes |
| 60 FPS minimum, 120 Hz where available | Perf overlay (`Ctrl+Shift+F12`): frame interval average / p95 |
| Minimal pen-to-ink latency | Perf overlay `ink` = digitiser timestamp → wet present (software portion); end-to-end with a high-speed camera (see HARDWARE_TESTING.md) |
| Screenshot → annotation ≤ 1 s (app running) | Log line `Screenshot ready for annotation: N ms in app, M ms since capture` + companion log `Delivered after N ms` |
| Minimal idle CPU | Task Manager: 0 % with a note open and no input; companion 0 % |
| Hundreds of pages | Benchmarks below + on-device scrolling through a 300-page note |

## Implemented techniques

GPU rendering (Win2D/Direct2D), wet/dry layer split with direct swap-chain presents, viewport
culling, per-page raster caches at third-octave zoom buckets with vector fallback at deep zoom,
incremental stroke append, ≤2 re-rasterisations per frame, cache eviction outside the viewport,
cached stroke geometry, lazy image decoding off-thread, asynchronous incremental saves of dirty
pages only, immutable snapshots (no locks), cancellation of obsolete library loads, kinetic loop
only while active, ReadyToRun + tiered PGO for startup, no XAML parsing.

## Engine benchmarks (CPU, Linux container, 4 vCPU x64, .NET 10.0.15)

`dotnet run -c Release --project bench/NativeWrite.Benchmarks`

| Operation | Result |
|---|---|
| Outline, typical word stroke (60 samples) | 26 µs |
| Outline, 250 samples (~1 s at 240 Hz) | 89 µs |
| Outline, 1000 samples (committed / live) | 0.35 ms / 0.5 ms |
| Input router, pen move event | 0.1 µs |
| Area-erase test vs full page (1500 strokes) | 62 µs |
| Lasso selection over full page | 1.0 ms |
| Encode / decode full page (81 k samples, 669 KB) | 3.9 ms / 1.8 ms |
| Visible-page query, 500 pages | 0.4 µs |
| Autosave after one stroke, 200-page note (background thread) | 11.5 ms |
| UI-thread snapshot, 200 pages | 29 µs |
| Open + load 200-page / 20 000-stroke note (8.7 MB) | 131 ms |
| PDF export, same note (vector) | 1.7 s, 20.9 MB |

### NativeWrite PDF and Presenter (same harness)

| Operation | Result |
|---|---|
| PDF open, 600 pages (progressive: first page available, rest parsed lazily) | 18 ms |
| PDF first page render, A4 @ 96 dpi | 10 ms |
| PDF page render, A4 @ 192 dpi (2× zoom) | 1.2 ms |
| PDF thumbnail render, A4 @ 24 dpi | 0.14 ms |
| Presentation open, 31-slide `.pptx` (integrated DeckCraft engine) | 7 ms |
| Slide render 1920×1080, edit view (vello_cpu, CPU) | 2.4 ms |
| Slide thumbnail 240×135 | 0.1 ms |
| Slide-show frame 1920×1080 | 1.9 ms |

These use simple generated documents (template lines, title/content slides). Image-heavy PDFs and
decks with many pictures/effects will be slower and should be measured on device with real
files. Targets: a PDF's first page visible ≤ 500 ms from double-click with the app running, and a
show frame ≤ 8 ms so transitions hold 120 Hz on 1080p (CPU rendering: for 4K displays expect 60 Hz).

History: outline simplification + fast number formatting cut that PDF export from 11.9 s / 39 MB.
Surface Go 2 (Core m3, the minimum-performance target), Surface Pro (Snapdragon X / Core Ultra) numbers should be collected with the same harness and
added here, together with the on-device metrics above.
