# DeckCraft integration (NativeWrite Presenter)

NativeWrite's built-in presentation engine is [DeckCraft](https://github.com/storytold/deckcraft)
(MIT OR Apache-2.0). DeckCraft is a Rust PowerPoint-compatible editor. It provides the PPTX
model, the command engine, the vello_cpu renderer and the animation timeline, and NativeWrite
reuses all of these **unmodified**.

```
NativeWrite.App (C#, WinUI)                        native/nwdeck (Rust cdylib → nwdeck.dll)
 PresentationView / SlideCanvas / ShowWindow        ┌───────────────────────────────────────┐
   │ DeckEngine (NativeWrite.Present)               │ C ABI (abi_version = 1)               │
   └── LibraryImport nwdeck_* ─────────────────────►│  session: execute(id, json), pointer, │
                                                    │  key, type_text, set_tool, state      │
                                                    │  snapshot + render (RGBA, premult.)   │
                                                    │  show_start/nav/frame/info            │
                                                    │  commit_ink (annotations → ink shapes)│
                                                    └──────────────┬────────────────────────┘
                                                                   ▼
                                     deckcraft-engine / -anim / -render / -model / -geom
                                                   (git dependency, pinned rev)
```

## Why a C ABI bridge instead of a fork
- The upstream code stays byte-for-byte upstream, so attribution and licence obligations are
  simple, and updating means changing one hash.
- The engine's command surface is JSON (`engine.execute`, which is also what DeckCraft's MCP server and
  control channel use). The bridge therefore has to expose only a handful of functions, and NativeWrite
  gets every DeckCraft command (slides, text, shapes, tables, animations, transitions, themes, …).
- NativeWrite keeps its own UI, ink pipeline and pen handling (priority 1: handwriting feel).

## Pinned upstream
| | |
|---|---|
| Repository | https://github.com/storytold/deckcraft |
| Revision | `d3fce58facfdbf8354806daf6fd8776768dd77fa` |
| Patch | `[patch.crates-io] krilla` → storytold/craft-libs `8fa4db64…` (mirrors DeckCraft's own workspace patch) |
| Lockfile | `native/nwdeck/Cargo.lock`, seeded from DeckCraft's lockfile so versions match upstream CI |

## Updating DeckCraft
1. Change `rev` for every `deckcraft-*` dependency in `native/nwdeck/Cargo.toml`. If upstream changed
   its `[patch.crates-io]` section, copy that over too.
2. Run `cargo update -p deckcraft-engine`, or copy the upstream `Cargo.lock` again, then `cargo build --release`.
3. Run `cargo test --release` (bridge integration tests in `native/nwdeck/tests/it`) and
   `dotnet test tests/NativeWrite.Tests` (`PresentTests`: PPTX round-trip, show, ink commit).
4. Regenerate `docs/licenses/nwdeck-crates.md` (see the script in the commit that added it) and
   copy the upstream `NOTICE`/licence files into `docs/licenses/` if they changed.
5. Update the revision in this file and in `THIRD-PARTY-NOTICES.md`.

If an upstream API used by the bridge changes (for example `resolve::xfrm`, `cmd::text::caret_line`, `ShowState`),
fix it in `native/nwdeck/src/lib.rs`. The C ABI and `abi_version` stay stable for the C# side.
Bump `abi_version` only for an incompatible ABI change. `NwDeckNative.IsAvailable` refuses to
load any other version.

## Building
- Linux/macOS (tests): `cargo build --release --manifest-path native/nwdeck/Cargo.toml`. The test
  project copies `target/release/libnwdeck.so` to its output folder.
- Windows: `build.ps1` builds `x86_64-pc-windows-msvc` and `aarch64-pc-windows-msvc` and ships
  `nwdeck.dll` next to `NativeWrite.exe`. CI does the same.

## How annotations reach the PPTX
Show ink lives in NativeWrite's annotation layer, with one page per slide id, sized in slide millimetres.
**Keep annotations** replays each stroke through DeckCraft's own ink tool (`nwdeck_commit_ink`),
which creates native ink shapes. They therefore round-trip through PowerPoint like ink drawn there.
Annotations can also be exported to PDF, or turned into a NativeWrite notebook with the slides as
page backgrounds.
