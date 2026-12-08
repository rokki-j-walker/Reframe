#define MyAppName "Reframe"
; BLD-17/DOC-16: the release version must follow the csproj — CI and
; scripts\build-installer.ps1 pass it with /DMyAppVersion=<version>; the
; literal below is only a last-resort fallback for a manual ISCC run.
#ifndef MyAppVersion
  #define MyAppVersion "0.1.6"
#endif
#define MyAppPublisher "Reframe"
#define MyAppExeName "Reframe.exe"

; Two installers share this script (see scripts\build-installer.ps1):
;   - default SourceDir/OutputBase -> self-contained build (.NET inside),
;     artifact Reframe-<v>-setup-windows-x64.exe (the updater takes it);
;   - /DSourceDir=...win-x64-no-dotnet /DOutputBase=Reframe-<v>-without-dotnet-setup-x64
;     -> framework-dependent build for machines that already have .NET.
#ifndef SourceDir
  #define SourceDir "..\bin\Release\net8.0-windows\publish\win-x64"
#endif

[Setup]
; AppId chains upgrades of this product (Inno sees its own previous install
; natively). Nothing else about earlier editions is handled here — on
; 2026-12-08 the old-version removal and all compatibility layers were
; dropped by explicit decision: the installer is a plain, clean install.
AppId={{D7A2C0B0-5A4A-4F6C-9B3E-8E6A2F1D4C77}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppName}
; Program Files instead of the per-user AppData folder: the product is now
; machine-wide, like the Python edition before it (UAC is the price).
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
OutputDir=Output
; The filename is parameterised so the same script packs both variants.
#ifndef OutputBase
OutputBaseFilename=Reframe-{#MyAppVersion}-setup-windows-x64
#else
OutputBaseFilename={#OutputBase}
#endif
SetupIconFile=..\Assets\reframe.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode=x64compatible
; UPD-01: detect the running app so the installer never replaces a locked
; exe — it asks to close Reframe and restarts it after the update.
AppMutex=Reframe.SingleInstance.7D2F1B7C
CloseApplications=yes
RestartApplications=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
; The language packs must ship even if the top-level wildcard ever misses
; directories: without lang\*.json the app shows raw localization keys
; (found on 2026-12-08 in a live install). If the source is missing, ISCC
; fails the build instead of shipping a broken UI.
Source: "{#SourceDir}\lang\*"; DestDir: "{app}\lang"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
