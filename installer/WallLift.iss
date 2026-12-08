#define MyAppName "WallLift"
; BLD-17/DOC-16: the release version must follow the csproj — CI and
; scripts\build-installer.ps1 pass it with /DMyAppVersion=<version>; the
; literal below is only a last-resort fallback for a manual ISCC run.
#ifndef MyAppVersion
  #define MyAppVersion "0.1.5a"
#endif
#define MyAppPublisher "WallLift"
#define MyAppExeName "WallLift.exe"

[Setup]
AppId={{D7A2C0B0-5A4A-4F6C-9B3E-8E6A2F1D4C77}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=Output
OutputBaseFilename=WallLift-{#MyAppVersion}-setup-windows-x64
SetupIconFile=..\Assets\walllift.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode=x64compatible
; UPD-01: detect the running app so the installer never replaces a locked
; exe — it asks to close WallLift and restarts it after the update.
AppMutex=WallLift.SingleInstance.7D2F1B7C
CloseApplications=yes
RestartApplications=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "..\bin\Release\net8.0-windows\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent
