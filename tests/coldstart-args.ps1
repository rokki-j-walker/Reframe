<#
  FUN-29 e2e: command-line arguments must reach the main window.

    A. Cold start  — `Reframe.exe <folder>` on a not-running app fills the
       source path. Before the fix e.Args was only ever forwarded to an
       *already running* instance through the pipe, so this was ignored.
    B. Pipe route  — a second launch while the app runs must behave exactly
       like the cold-start route (same ApplyExternalArguments code path).

  The value is asserted through the persisted `last_folder` key: closing the
  window saves exactly what is in the folder box, so the check covers the
  whole chain argument -> UI -> settings. UIA ValuePattern is unusable here —
  it reports an empty string for *every* WPF TextBox in this environment
  (verified against QualityBox/OutputFolderBox, which are known non-empty).

  Everything runs against a sandboxed %APPDATA% (settings + logs), so the
  real user profile is never touched, and the window opens on the secondary
  monitor because WallLift test runs must not use the primary screen.
#>
param(
    [string]$Exe,
    [int]$Screen = 2,
    # Optional evidence screenshot of the window right after the cold-start
    # check (PrintWindow works even when the window is covered).
    [string]$ShotPath
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class ColdStart {
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, int flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }
}
'@

if (-not $Exe) {
    $Exe = Join-Path $PSScriptRoot "..\bin\Debug\net8.0-windows\Reframe.exe"
}
$exePath = (Resolve-Path $Exe).Path

$hasSecondary = @([System.Windows.Forms.Screen]::AllScreens |
    Where-Object { -not $_.Primary }).Count -gt 0
if ($Screen -ge 2 -and -not $hasSecondary) {
    throw "Screen $Screen requested but no secondary monitor is attached."
}

# The single-instance mutex is global: a running WallLift would swallow the
# arguments (and receive them in its own, non-sandboxed session).
$running = @(Get-Process -Name "Reframe" -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) {
    throw "Reframe is already running (PID $($running[0].Id)) — close it before this check."
}

$sandbox = Join-Path ([System.IO.Path]::GetTempPath()) `
    ("walllift_coldstart_" + [Guid]::NewGuid().ToString("N"))
$folderA = Join-Path $sandbox "folderA"
$folderB = Join-Path $sandbox "folderB"
$folderC = Join-Path $sandbox "folderC"
# The app's profile folder: renamed WallLift -> Reframe in a155a5c (same
# fix as ui-matrix.ps1) - settings written to the old subdir were never read.
$settingsDir = Join-Path $sandbox "Reframe"
$settingsFile = Join-Path $settingsDir "settings.json"

$oldAppData = $env:APPDATA
$oldScreen = $env:REFRAME_TEST_SCREEN
$processes = New-Object 'System.Collections.Generic.List[object]'

function Start-WallLift([string[]]$arguments) {
    $argLine = ($arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
    $p = if ($argLine) {
        Start-Process -FilePath $exePath -ArgumentList $argLine -PassThru
    } else {
        Start-Process -FilePath $exePath -PassThru
    }
    [void]$script:processes.Add($p)

    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline) {
        $p.Refresh()
        if ($p.MainWindowHandle -ne [IntPtr]::Zero) { break }
        if ($p.HasExited) { break }
        Start-Sleep -Milliseconds 250
    }
    $p.Refresh()
    if ($p.HasExited -or $p.MainWindowHandle -eq [IntPtr]::Zero) {
        throw "Main window did not appear (exited=$($p.HasExited))."
    }
    # Loaded applies arguments that were buffered before it ran.
    Start-Sleep -Seconds 2
    return $p
}

function Close-WallLift($p) {
    # WM_CLOSE -> Window_Closing -> SaveSettings (REG-01).
    [void][ColdStart]::PostMessage($p.MainWindowHandle, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
    $deadline = (Get-Date).AddSeconds(20)
    while ((Get-Date) -lt $deadline) {
        $p.Refresh()
        if ($p.HasExited) { return }
        Start-Sleep -Milliseconds 250
    }
    throw "Window did not close gracefully within 20 s."
}

function Save-WindowShot([IntPtr]$hWnd, [string]$path) {
    $r = New-Object ColdStart+RECT
    if (-not [ColdStart]::GetWindowRect($hWnd, [ref]$r)) { return $false }
    $w = $r.Right - $r.Left
    $h = $r.Bottom - $r.Top
    if ($w -le 0 -or $h -le 0) { return $false }

    $bmp = New-Object System.Drawing.Bitmap($w, $h)
    try {
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $hdc = $g.GetHdc()
        [ColdStart]::PrintWindow($hWnd, $hdc, 2) | Out-Null
        $g.ReleaseHdc($hdc)
        $g.Dispose()
        $dir = Split-Path $path -Parent
        if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
        $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        Write-Host "PASS: screenshot -> $path"
        return $true
    }
    finally { $bmp.Dispose() }
}

function Get-LastFolder {
    $json = Get-Content $settingsFile -Raw | ConvertFrom-Json
    return [string]$json.last_folder
}

function Assert-LastFolder([string]$expected, [string]$tag) {
    Start-Sleep -Milliseconds 500   # let the atomic write land
    $actual = Get-LastFolder
    if (-not [string]::Equals($actual, $expected, [StringComparison]::OrdinalIgnoreCase)) {
        throw "$tag`: expected last_folder '$expected', got '$actual'."
    }
    Write-Host "PASS: $tag -> $actual"
}

try {
    # Sandbox: pre-create settings so the first-launch dialog does not appear.
    New-Item -ItemType Directory -Force -Path $folderA, $folderB, $folderC, $settingsDir | Out-Null
    Set-Content -Path $settingsFile -Encoding UTF8 -Value `
        '{"schema_version":3,"language":"en","appearance_mode":"Dark","save_settings":true,"last_folder":""}'

    $env:APPDATA = $sandbox
    $env:REFRAME_TEST_SCREEN = "$Screen"

    # --- A. cold start with a folder argument ---
    $a = Start-WallLift @($folderA)
    if ($ShotPath) {
        if (-not (Save-WindowShot $a.MainWindowHandle $ShotPath)) {
            throw "Could not capture the window for '$ShotPath'."
        }
    }
    Close-WallLift $a
    Assert-LastFolder $folderA "cold start applied its own command line"

    # --- A2. a second cold start overwrites the previous value ---
    $b = Start-WallLift @($folderB)
    Close-WallLift $b
    Assert-LastFolder $folderB "second cold start applied its argument"

    # --- B. pipe activation must behave like the cold-start route ---
    $first = Start-WallLift @()
    $second = Start-Process -FilePath $exePath -ArgumentList ('"' + $folderC + '"') -PassThru
    [void]$script:processes.Add($second)

    $waited = 0
    while (-not $second.HasExited -and $waited -lt 20) {
        Start-Sleep -Seconds 1
        $waited++
    }
    if (-not $second.HasExited) {
        throw "Second instance did not exit — single instance is broken."
    }
    if ($second.ExitCode -ne 0) {
        throw "Second instance exited with $($second.ExitCode) instead of 0."
    }
    Write-Host "PASS: second instance exited (single instance intact)"

    $first.Refresh()
    if ($first.HasExited) { throw "The first instance exited during activation." }

    Close-WallLift $first
    Assert-LastFolder $folderC "pipe activation applied the argument"

    Write-Host "ALL CHECKS PASSED"
}
finally {
    foreach ($p in $processes) {
        try {
            $p.Refresh()
            if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
        } catch { }
    }
    $env:APPDATA = $oldAppData
    $env:REFRAME_TEST_SCREEN = $oldScreen
    try {
        if (Test-Path $sandbox) { Remove-Item $sandbox -Recurse -Force }
    } catch { }
}
