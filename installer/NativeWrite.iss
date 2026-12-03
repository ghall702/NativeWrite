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
Name: "openwith"; Description: "Offer NativeWrite in ""Open with"" for PDFs and presentations (your default apps are not changed)"; GroupDescription: "Files:"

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

; ---- PDFs and presentations: registration only (documented Default Programs mechanism) ----
; ProgIDs + OpenWithProgids put NativeWrite in "Open with"; Capabilities + RegisteredApplications list
; it in Settings > Default apps. Existing defaults are never replaced (Windows protects them with
; UserChoice); the user picks NativeWrite there, e.g. via Settings > "Make NativeWrite my default PDF viewer".
Root: HKA; Subkey: "Software\Classes\NativeWrite.Pdf"; ValueType: string; ValueName: ""; ValueData: "PDF document"; Tasks: openwith; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\NativeWrite.Pdf"; ValueType: string; ValueName: "FriendlyTypeName"; ValueData: "PDF document"; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\NativeWrite.Pdf\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\NativeWrite.exe,0"; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\NativeWrite.Pdf\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\NativeWrite.exe"" ""%1"""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\NativeWrite.Presentation"; ValueType: string; ValueName: ""; ValueData: "Presentation"; Tasks: openwith; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\NativeWrite.Presentation\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\NativeWrite.exe,0"; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\NativeWrite.Presentation\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\NativeWrite.exe"" ""%1"""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\NativeWrite.Presentation\shell\show"; ValueType: string; ValueName: ""; ValueData: "Present with NativeWrite"; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\NativeWrite.Presentation\shell\show\command"; ValueType: string; ValueName: ""; ValueData: """{app}\NativeWrite.exe"" --present ""%1"""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\.pdf\OpenWithProgids"; ValueType: string; ValueName: "NativeWrite.Pdf"; ValueData: ""; Tasks: openwith; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\.pptx\OpenWithProgids"; ValueType: string; ValueName: "NativeWrite.Presentation"; ValueData: ""; Tasks: openwith; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\.ppt\OpenWithProgids"; ValueType: string; ValueName: "NativeWrite.Presentation"; ValueData: ""; Tasks: openwith; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\.ppsx\OpenWithProgids"; ValueType: string; ValueName: "NativeWrite.Presentation"; ValueData: ""; Tasks: openwith; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\.pps\OpenWithProgids"; ValueType: string; ValueName: "NativeWrite.Presentation"; ValueData: ""; Tasks: openwith; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\.potx\OpenWithProgids"; ValueType: string; ValueName: "NativeWrite.Presentation"; ValueData: ""; Tasks: openwith; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\.odp\OpenWithProgids"; ValueType: string; ValueName: "NativeWrite.Presentation"; ValueData: ""; Tasks: openwith; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\Applications\NativeWrite.exe"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "NativeWrite"; Tasks: openwith; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Applications\NativeWrite.exe\SupportedTypes"; ValueType: string; ValueName: ".pdf"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\NativeWrite.exe\SupportedTypes"; ValueType: string; ValueName: ".nwnote"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\NativeWrite.exe\SupportedTypes"; ValueType: string; ValueName: ".pptx"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\NativeWrite.exe\SupportedTypes"; ValueType: string; ValueName: ".ppt"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\NativeWrite.exe\SupportedTypes"; ValueType: string; ValueName: ".ppsx"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\NativeWrite.exe\SupportedTypes"; ValueType: string; ValueName: ".pps"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\NativeWrite.exe\SupportedTypes"; ValueType: string; ValueName: ".potx"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Applications\NativeWrite.exe\SupportedTypes"; ValueType: string; ValueName: ".odp"; ValueData: ""; Tasks: openwith
Root: HKA; Subkey: "Software\NativeWrite\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "NativeWrite"; Tasks: openwith; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\NativeWrite\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "Handwriting notes, PDF annotation and presentations with pen ink."; Tasks: openwith
Root: HKA; Subkey: "Software\NativeWrite\Capabilities"; ValueType: string; ValueName: "ApplicationIcon"; ValueData: "{app}\NativeWrite.exe,0"; Tasks: openwith
Root: HKA; Subkey: "Software\NativeWrite\Capabilities\FileAssociations"; ValueType: string; ValueName: ".pdf"; ValueData: "NativeWrite.Pdf"; Tasks: openwith
Root: HKA; Subkey: "Software\NativeWrite\Capabilities\FileAssociations"; ValueType: string; ValueName: ".nwnote"; ValueData: "NativeWrite.Note"; Tasks: openwith
Root: HKA; Subkey: "Software\NativeWrite\Capabilities\FileAssociations"; ValueType: string; ValueName: ".pptx"; ValueData: "NativeWrite.Presentation"; Tasks: openwith
Root: HKA; Subkey: "Software\NativeWrite\Capabilities\FileAssociations"; ValueType: string; ValueName: ".ppt"; ValueData: "NativeWrite.Presentation"; Tasks: openwith
Root: HKA; Subkey: "Software\NativeWrite\Capabilities\FileAssociations"; ValueType: string; ValueName: ".ppsx"; ValueData: "NativeWrite.Presentation"; Tasks: openwith
Root: HKA; Subkey: "Software\NativeWrite\Capabilities\FileAssociations"; ValueType: string; ValueName: ".pps"; ValueData: "NativeWrite.Presentation"; Tasks: openwith
Root: HKA; Subkey: "Software\NativeWrite\Capabilities\FileAssociations"; ValueType: string; ValueName: ".potx"; ValueData: "NativeWrite.Presentation"; Tasks: openwith
Root: HKA; Subkey: "Software\NativeWrite\Capabilities\FileAssociations"; ValueType: string; ValueName: ".odp"; ValueData: "NativeWrite.Presentation"; Tasks: openwith
Root: HKA; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "NativeWrite"; ValueData: "Software\NativeWrite\Capabilities"; Tasks: openwith; Flags: uninsdeletevalue

[Run]
Filename: "{app}\NativeWriteCapture.exe"; Parameters: "--tray"; Flags: nowait runasoriginaluser; Tasks: captureautostart
Filename: "{app}\NativeWrite.exe"; Description: "Launch NativeWrite"; Flags: nowait postinstall skipifsilent runasoriginaluser
; In-app updates run the installer silently with /RELAUNCH=1: start NativeWrite again afterwards.
Filename: "{app}\NativeWrite.exe"; Flags: nowait runasoriginaluser; Check: ShouldRelaunch

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/IM NativeWriteCapture.exe /F"; Flags: runhidden; RunOnceId: "StopCapture"
Filename: "{sys}\taskkill.exe"; Parameters: "/IM NativeWrite.exe /F"; Flags: runhidden; RunOnceId: "StopApp"

[Code]
function ShouldRelaunch: Boolean;
begin
  Result := ExpandConstant('{param:RELAUNCH|0}') = '1';
end;
