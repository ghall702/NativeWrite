# Third-party notices

NativeWrite is built on the components below. Everything shipped in the installer uses a
permissive licence (MIT, BSD, Apache-2.0, zlib-style or similar), or in a few cases a file-level
copyleft licence (MPL-2.0) that permits this use. **No GPL, AGPL or LGPL code is linked into or
shipped with NativeWrite.** Presentation engines the user installs separately (Microsoft
PowerPoint, LibreOffice, Apache OpenOffice, the standalone DeckCraft app) are **not** bundled.
NativeWrite only launches them through their documented interfaces (COM automation, command line,
DeckCraft's localhost control channel).

## NativeWrite Presenter: DeckCraft

| | |
|---|---|
| Project | DeckCraft, https://github.com/storytold/deckcraft |
| Copyright | © 2026 ArtCraft Team and the DeckCraft contributors |
| Licence | MIT **or** Apache-2.0, at your option (texts in `docs/licenses/DeckCraft-LICENSE-MIT.txt` and `docs/licenses/DeckCraft-LICENSE-APACHE.txt`) |
| Upstream NOTICE | `docs/licenses/DeckCraft-NOTICE.txt`, reproduced unmodified |
| Used | Unmodified crates `deckcraft-engine`, `-anim`, `-render`, `-model` and `-geom`, pinned to commit `d3fce58facfdbf8354806daf6fd8776768dd77fa`. They are linked into `nwdeck.dll` through NativeWrite's own C ABI bridge (`native/nwdeck`, MIT OR Apache-2.0). See `docs/DECKCRAFT.md`. |
| Trademarks | The ArtCraft/DeckCraft names and logos are trademarks of the ArtCraft Team and are not used as NativeWrite branding. NativeWrite names the engine only to give attribution. |

The Rust crates that DeckCraft pulls in are listed with their versions and licences in
`docs/licenses/nwdeck-crates.md`, which is generated from `Cargo.lock`. Points of note:
- **Symphonia** (audio decoding, used by DeckCraft's media support) is MPL-2.0. It is used
  unmodified, and its source is available from crates.io.
- **epaint_default_fonts** bundles Ubuntu Light (Ubuntu Font Licence 1.0), plus Hack and Noto Emoji
  (MIT, Bitstream Vera, OFL-1.1).
- Crates offering a choice of licence that includes LGPL (for example `r-efi`) are used under their
  MIT/Apache-2.0 option.
- DeckCraft also embeds Lucide icon paths (ISC). Their attribution is in DeckCraft's NOTICE.

## NativeWrite PDF: PDFStudio and PDFium

| Component | Licence | Used for |
|---|---|---|
| PDFStudio core (https://github.com/ghall702/PDFStudio), vendored into `src/NativeWrite.Pdf/Vendor` with namespaces renamed | Same owner as NativeWrite; reuse permitted by the owner | PDFium interop, progressive open, render scheduler, bitmap cache, annotations, text, search, outline, links |
| PDFium via `bblanchon.PDFium.Win32` 158.0.8125 (non-V8 build: **no JavaScript engine**) | BSD-3-Clause (PDFium); MIT (packaging) | Rendering, text, annotations, saving, printing |
| Libraries bundled with PDFium: FreeType, libjpeg-turbo, libpng, zlib, OpenJPEG, Little-CMS, libtiff, Abseil, ICU data | FreeType Licence, IJG/BSD-3, libpng, zlib, BSD-2, MIT, libtiff, Apache-2.0, Unicode | Fonts, images and colour management inside PDFium |

FreeType is used under the FreeType Licence, which requires this credit: *Portions of this software
are copyright © The FreeType Project (www.freetype.org). All rights reserved.*

## App platform

| Component | Licence |
|---|---|
| .NET runtime (self-contained) | MIT |
| Windows App SDK / WinUI 3 | MIT (WinUI), Microsoft Software License (Windows App SDK runtime redistributable) |
| Win2D | MIT |
| Microsoft.Data.Sqlite + SQLitePCLRaw (e_sqlite3) | MIT / Apache-2.0; SQLite is public domain |
| Hershey fonts (README showcase renderer only, not shipped) | Public-domain-style Hershey licence |
