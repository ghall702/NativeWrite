# File associations

NativeWrite uses only Windows' documented registration mechanisms. It **never** writes `UserChoice`
keys, never resets other apps' associations, and never changes a default without the user acting
in Windows Settings. Windows 10/11 protect the default-app choice with a hash, and NativeWrite
does not try to get around that.

## What the installer registers
These go under `HKCU` for a per-user install, or `HKLM` when "all users" is chosen (Inno Setup `HKA`).
The PDF and presentation entries are an optional installer task, on by default: *Offer
NativeWrite in "Open with" for PDFs and presentations*.

| Registration | Purpose |
|---|---|
| `Software\Classes\NativeWrite.Note` + `.nwnote` default | NativeWrite's own format (task *Open .nwnote files with NativeWrite*) |
| `Software\Classes\NativeWrite.Pdf` (open verb) | ProgID for PDFs |
| `Software\Classes\NativeWrite.Presentation` (open + *Present with NativeWrite* verb, `--present`) | ProgID for presentations |
| `Software\Classes\.pdf\OpenWithProgids\NativeWrite.Pdf` | Appears in **Open with** for PDFs; doesn't change the default |
| `Software\Classes\{.pptx,.ppt,.ppsx,.pps,.potx,.odp}\OpenWithProgids\NativeWrite.Presentation` | Appears in **Open with** for presentations |
| `Software\Classes\Applications\NativeWrite.exe\SupportedTypes` | Open-with list for the executable |
| `Software\NativeWrite\Capabilities` (+ `FileAssociations`) and `Software\RegisteredApplications\NativeWrite` | Lists NativeWrite in **Settings › Apps › Default apps** |

Uninstalling removes the ProgIDs, the `OpenWithProgids` values, `Capabilities` and the
`RegisteredApplications` value. Windows then falls back to the user's previous app.

## "Make NativeWrite my default PDF viewer"
In Settings › PDFs and presentations, this button opens
`ms-settings:defaultapps?registeredAppUser=NativeWrite`, or `registeredAppMachine` for an all-users
install. That is the documented URI for an app's own page in Default apps (Windows 11). On builds
that don't support it, the general Default apps page opens. The user then chooses NativeWrite
for `.pdf` themselves.

## Opening files
- Double-click or *Open with* passes the path on the command line. A running instance receives it
  over the named pipe and opens it: in an idle window, or in a new window if the current one has a
  document open (so several PDFs can be open side by side).
- File type is detected **by content** (`DocumentTypes.Detect`: `%PDF-`, SQLite with NativeWrite's
  application id, OLE compound file, ZIP with `ppt/`), so a renamed file still opens correctly.
