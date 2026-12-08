#define MyAppName "Reframe"
; BLD-17/DOC-16: the release version must follow the csproj — CI and
; scripts\build-installer.ps1 pass it with /DMyAppVersion=<version>; the
; literal below is only a last-resort fallback for a manual ISCC run.
#ifndef MyAppVersion
  #define MyAppVersion "0.1.6"
#endif
#define MyAppPublisher "Reframe"
#define MyAppExeName "Reframe.exe"

[Setup]
; AppId is deliberately unchanged since the C# era: it chains upgrades of
; this product. The *previous* product (Python "WallLift") had a different
; AppId ({8D6D72C4-...}) — Inno cannot see it, so RemovePreviousInstalls()
; below removes it explicitly (2026-12-08: that mismatch is what left two
; copies of the app side by side).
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
OutputBaseFilename=Reframe-{#MyAppVersion}-setup-windows-x64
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
Source: "..\bin\Release\net8.0-windows\publish\win-x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
// ---------------------------------------------------------------------------
// Upgrade contract: REMOVE THE PREVIOUS APPLICATION FIRST, THEN INSTALL.
//
// The previous product ("WallLift", Python edition) registered itself under
// a different AppId, so Inno's built-in previous-installation detection never
// saw it and the new copy landed next to the old one (two apps on one machine,
// 2026-12-08). This block makes the removal explicit and silent:
//   1) stop the old process (it is named WallLift.exe too — it may still be
//      closing right after handing this installer over from the updater);
//   2) find every previous installation by DisplayName in HKLM/HKCU (both
//      bitness views) plus the well-known default folders, delete its files;
//   3) drop its Start Menu / desktop shortcuts and its uninstall registry
//      entries so "Installed apps" lists only this version.
// User data in %APPDATA%\WallLift is never touched.
// ---------------------------------------------------------------------------

// Only known product folder names may be deleted — a guard against acting on
// a bogus InstallLocation value written by something else.
function IsKnownAppDir(Dir: String): Boolean;
var
  Leaf: String;
begin
  Leaf := LowerCase(ExtractFileName(RemoveBackslash(Dir)));
  Result := (Leaf = 'walllift') or (Leaf = 'reframe') or (Leaf = 'imagesizer');
end;

procedure DeleteDirIfKnown(Dir: String);
begin
  Dir := RemoveBackslash(Dir);
  if (Dir <> '') and IsKnownAppDir(Dir) and DirExists(Dir) then
    DelTree(Dir, True, True, True);
end;

// "C:\Path\unins000.exe" /SILENT -> "C:\Path\" (best effort).
function DirFromUninstallString(UninstallString: String): String;
var
  S: String;
  P: Integer;
begin
  Result := '';
  S := Trim(UninstallString);
  if S = '' then
    Exit;
  if S[1] = '"' then
  begin
    Delete(S, 1, 1);
    P := Pos('"', S);
    if P > 0 then
      S := Copy(S, 1, P - 1);
  end
  else
  begin
    P := Pos('.exe', LowerCase(S));
    if P > 0 then
      S := Copy(S, 1, P + 3)
    else
      S := '';
  end;
  if S <> '' then
    Result := ExtractFilePath(S);
end;

procedure RemovePreviousInstalls();
var
  UninstallKey: String;
  Roots: array[0..3] of Integer;
  SubKeys: TArrayOfString;
  I, J: Integer;
  Key, DisplayName, InstallLocation, UninstallString, Dir: String;
begin
  UninstallKey := 'Software\Microsoft\Windows\CurrentVersion\Uninstall';
  // Old Python edition = machine-wide/admin (HKLM64 + HKLM32);
  // older C# edition = per-user (HKCU); cover every combination.
  Roots[0] := HKLM64;
  Roots[1] := HKLM32;
  Roots[2] := HKCU64;
  Roots[3] := HKCU32;

  for I := 0 to 3 do
  begin
    if RegGetSubkeyNames(Roots[I], UninstallKey, SubKeys) then
    begin
      for J := 0 to GetArrayLength(SubKeys) - 1 do
      begin
        Key := UninstallKey + '\' + SubKeys[J];
        if not RegQueryStringValue(Roots[I], Key, 'DisplayName', DisplayName) then
          Continue;
        if not ((SameText(DisplayName, 'WallLift') or
                 SameText(DisplayName, 'Reframe') or
                 SameText(DisplayName, 'ImageSizer'))) then
          Continue;

        // Preferred: Inno writes InstallLocation; fall back to the folder of
        // the uninstaller executable for non-Inno installers.
        Dir := '';
        if RegQueryStringValue(Roots[I], Key, 'InstallLocation', InstallLocation) then
          Dir := InstallLocation;
        if (Dir = '') and RegQueryStringValue(Roots[I], Key, 'UninstallString', UninstallString) then
          Dir := DirFromUninstallString(UninstallString);
        DeleteDirIfKnown(Dir);

        RegDeleteKeyIncludingSubkeys(Roots[I], Key);
      end;
    end;
  end;

  // Leftovers of installs whose registry entry is already gone (e.g. deleted
  // by hand) at the default locations of both editions.
  DeleteDirIfKnown(ExpandConstant('{autopf}\WallLift'));
  DeleteDirIfKnown(ExpandConstant('{autopf}\ImageSizer'));
  DeleteDirIfKnown(ExpandConstant('{localappdata}\Programs\WallLift'));
end;

procedure DeleteOldShortcuts();
begin
  // The old product's Start Menu group and desktop shortcut (the product is
  // called Reframe now; both groups would coexist otherwise).
  DelTree(ExpandConstant('{commonprograms}\WallLift'), True, True, True);
  DelTree(ExpandConstant('{userprograms}\WallLift'), True, True, True);
  DeleteFile(ExpandConstant('{commondesktop}\WallLift.lnk'));
  DeleteFile(ExpandConstant('{userdesktop}\WallLift.lnk'));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  // 1) old process first — it holds files in the old folder, and a fresh
  // Reframe.exe does not exist yet, so killing by the old name is safe here.
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM WallLift.exe', '',
    SW_HIDE, ewWaitUntilTerminated, ResultCode);
  // 2) old application: files, shortcuts, registry entries — all gone.
  RemovePreviousInstalls();
  DeleteOldShortcuts();
  // 3) only after that Setup copies the new files (this hook runs before
  // [Files]).
  Result := '';
end;
