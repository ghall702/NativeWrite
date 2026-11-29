# Storage and the `.nwnote` format

## Where things live

| What | Location | Portable? |
|---|---|---|
| Notes library | `Documents\NativeWrite` by default; change in **Settings → Notes library** | **Yes** — copy the folder to any PC/drive and choose it in Settings |
| A note | `<library>\<folders…>\<Title>.nwnote` (title = file name) | Yes, one file |
| Deleted notes | `<library>\.trash\` (hidden) | Yes |
| Preferences (device profile, tools, library path) | `%LocalAppData%\NativeWrite\preferences.json` | No (per device) |
| Library index cache (thumbnails/metadata) | `%LocalAppData%\NativeWrite\library-index.db` | No; safe to delete, rebuilt automatically |
| Capture inbox (transient PNGs) | `%LocalAppData%\NativeWrite\Inbox` | No; cleaned after import / after 24 h |
| Logs | `%LocalAppData%\NativeWrite\Logs` | No |

Moving the library (**Move library…**) copies every file, verifies sizes, switches the app to the new
folder and only then deletes the originals. **Use a different folder…** simply points the app at an
existing library (e.g. one you copied from another computer). Renaming or moving `.nwnote` files in
File Explorer is fine; the library refreshes automatically.

## `.nwnote` file

An SQLite 3 database (`PRAGMA application_id = 0x4E575254` "NWRT", `user_version` = format version)
using the rollback journal (not WAL) so that a closed note is exactly one file.

```sql
meta(key TEXT PRIMARY KEY, value TEXT)          -- see keys below
pages(id BLOB PRIMARY KEY,                      -- GUID (16 bytes)
      ordinal INTEGER, width_mm REAL, height_mm REAL,
      template TEXT, background INTEGER NULL,   -- ARGB override, NULL = document background
      revision INTEGER, modified_utc TEXT,
      content BLOB)                             -- PageCodec binary (below)
assets(id TEXT PRIMARY KEY,                     -- lowercase hex SHA-256 of data (deduplicated)
       mime TEXT, width INTEGER, height INTEGER, created_utc TEXT, data BLOB)
thumbnail(id INTEGER PRIMARY KEY CHECK(id = 1), png BLOB)
```

`meta` keys: `format` ("NativeWrite note"), `format_version`, `app_version`, `id` (note GUID),
`title`, `created_utc`, `modified_utc` (ISO 8601 UTC), `settings` (JSON page settings: orientation,
mode, scroll direction, background, default template), `view` (JSON last page/zoom/offset),
`page_count`. The file system created/modified times are kept equal to `created_utc`/`modified_utc`.

### Page content (`PageCodec`, little-endian)

```
"NWPC" u16 version
section* : u8 type, varint length, payload      (unknown types are skipped → forward compatible)
type 1 strokes: varint n, n × stroke
  stroke: guid id, u8 tool, u32 argb, f32 width_mm, f32 opacity, u8 flags(1=pressure,2=tilt,4=time),
          varint count, count × { zigzag-varint dx, dy  (0.01 mm units, delta from previous),
                                   [u16 pressure], [i8 tiltX, i8 tiltY], [varint dt_ms] }
type 2 images: varint n, n × { guid id, string asset_id, f32×4 bounds_mm, f32×4 crop(0..1),
                               u8 locked, varint px_w, varint px_h }
```
Typical handwriting: ~8 bytes per sample including pressure, tilt and timing.

### Compatibility rules

- Readers must ignore unknown `meta` keys and unknown page sections.
- Additive changes bump nothing; breaking changes bump `user_version` and add a migration in
  `NoteFile.Migrate`. Files with a newer `user_version` are refused with a clear message.
- Editable export = the `.nwnote` itself ("Save a copy" uses `VACUUM INTO` for a consistent copy).
