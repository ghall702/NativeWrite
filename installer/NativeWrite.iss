; NativeWrite installer (Inno Setup 6). Build with build.ps1, or:
;   iscc /DArch=x64 /DSourceDir=..\artifacts\publish\x64 /DAppVersion=0.1.0 NativeWrite.iss
; Installs per-user by default (no admin needed); IT can choose "all users" in the dialog.
; Your notes library (Documents\NativeWrite) is never touched by install or uninstall.

#ifndef Arch
  #define Arch "x64"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\publish\" + Arch
#endif
#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif

[Setup]
AppId={{6E1B7C2A-4F1D-4B8E-9A43-2C6D3B5E7F10}
AppName=NativeWrite
AppVersion={#AppVersion}
AppVerName=NativeWrite {#AppVersion}
AppPublisher=NativeWrite
DefaultDirName={autopf}\NativeWrite
DefaultGroupName=NativeWrite
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=Output
OutputBaseFilename=NativeWrite-{#AppVersion}-{#Arch}-setup
SetupIconFile=NativeWrite.ico
UninstallDisplayIcon={app}\NativeWrite.exe
UninstallDisplayName=NativeWrite
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ChangesAssociations=yes
CloseApplications=yes
RestartApplications=no
MinVersion=10.0.19041
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Shortcuts:"
Name: "capturedesktop"; Description: "Create a desktop shortcut for NativeWrite &Capture (one-click screenshot)"; GroupDescription: "Shortcuts:"; Flags: unchecked
Name: "captureautostart"; Description: "Start NativeWrite Capture in the system tray when I sign in"; GroupDescription: "Screen capture:"
Name: "associate"; Description: "Open .nwnote files with NativeWrite"; GroupDescription: "Files:"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\NativeWrite"; Filename: "{app}\NativeWrite.exe"; AppUserModelID: "NativeWrite.App"
; Pin this one to the taskbar: one click captures the screen and opens it ready to annotate.
Name: "{group}\NativeWrite Capture"; Filename: "{app}\NativeWriteCapture.exe"; IconFilename: "{app}\NativeWriteCapture.ico"; Comment: "Capture your screen and annotate it in NativeWrite"; AppUserModelID: "NativeWrite.Capture"
Name: "{autodesktop}\NativeWrite"; Filename: "{app}\NativeWrite.exe"; Tasks: desktopicon
Name: "{autodesktop}\NativeWrite Capture"; Filename: "{app}\NativeWriteCapture.exe"; IconFilename: "{app}\NativeWriteCapture.ico"; Tasks: capturedesktop

[Registry]
; Per-user (or per-machine when installed for all users) via HKA. Documented Run key for tray autostart.
Root: HKA; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "NativeWriteCapture"; ValueData: """{app}\NativeWriteCapture.exe"" --tray"; Tasks: captureautostart; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\.nwnote"; ValueType: string; ValueName: ""; ValueData: "NativeWrite.Note"; Tasks: associate; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\NativeWrite.Note"; ValueType: string; ValueName: ""; ValueData: "NativeWrite note"; Tasks: associate; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\NativeWrite.Note\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\NativeWrite.exe,0"; Tasks: associate
Root: HKA; Subkey: "Software\Classes\NativeWrite.Note\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\NativeWrite.exe"" ""%1"""; Tasks: associate

[Run]
Filename: "{app}\NativeWriteCapture.exe"; Parameters: "--tray"; Flags: nowait runasoriginaluser; Tasks: captureautostart
Filename: "{app}\NativeWrite.exe"; Description: "Launch NativeWrite"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/IM NativeWriteCapture.exe /F"; Flags: runhidden; RunOnceId: "StopCapture"
Filename: "{sys}\taskkill.exe"; Parameters: "/IM NativeWrite.exe /F"; Flags: runhidden; RunOnceId: "StopApp"
