<#
.SYNOPSIS
  Automated P0 UI matrix for WallLift (BLD-06).

.DESCRIPTION
  For every (language x theme) pair the app starts inside an APPDATA sandbox;
  every P0 window is opened, checked and screenshotted: first launch, Main,
  Design, AI settings, Update, warning dialogs, Progress (+ compact,
  + error-list run).

  Automatic checks - the script FAILS when one is violated:
    * the window lies inside a monitor work area (VIS-13/16/17);
    * the window is on the *requested* monitor, not just any (TST-03);
    * the window DPI scale matches -ExpectedScale when given (TST-03);
    * every expected control exists, is visible and is not clipped;
    * every visible Button exposes an accessible name (REL-07);
    * the first-launch language combo exposes an accessible name;
    * message dialogs open, show a non-empty body and close again.

  Dialogs are located by their probe control (UIA nests owned dialogs under
  their owner window, so a root-level window search is not enough).

  Screenshots land in -OutRoot. With -UpdateBaseline they are copied into
  the baseline folder; every later run compares window geometry (strict) and
  a scaled pixel difference against it. Geometry is fully automatic, a
  remaining pixel change still needs a human look.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File tests\ui-matrix.ps1
  powershell -ExecutionPolicy Bypass -File tests\ui-matrix.ps1 -UpdateBaseline
#>
param(
    [string]$Exe = (Join-Path $PSScriptRoot '..\bin\Debug\net8.0-windows\Reframe.exe'),
    [string]$OutRoot = (Join-Path $PSScriptRoot 'ui-matrix-output'),
    [string]$Baseline = (Join-Path $PSScriptRoot 'ui-matrix-baseline'),
    [int]$Screen = 2,
    # TST-03: assert the window DPI scale (100/125/150). 0 = report only.
    [int]$ExpectedScale = 0,
    [switch]$UpdateBaseline,
    [switch]$SkipProgress
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class WinShot {
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, int flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr hWnd);
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }
}
'@

$script:Failures = New-Object 'System.Collections.Generic.List[string]'
$script:Captures = New-Object 'System.Collections.Generic.List[object]'
$script:ProcessId = 0
$script:RealAppData = $env:APPDATA
# TST-03: require the secondary monitor whenever the test asks for screen 2
# and a secondary monitor actually exists.
$screens = [System.Windows.Forms.Screen]::AllScreens
$script:CheckSecondary = ($Screen -ge 2) -and (@($screens | Where-Object { -not $_.Primary }).Count -gt 0)

function Fail([string]$m) { [void]$script:Failures.Add($m); Write-Host "  FAIL  $m" -ForegroundColor Red }
function Pass([string]$m) { Write-Host "  ok    $m" }

# ---------- screenshots ---------------------------------------------------

function Save-WindowShot([IntPtr]$hWnd, [string]$path) {
    $r = New-Object WinShot+RECT
    if (-not [WinShot]::GetWindowRect($hWnd, [ref]$r)) { return $false }
    $w = $r.Right - $r.Left
    $h = $r.Bottom - $r.Top
    if ($w -le 0 -or $h -le 0) { return $false }

    $bmp = New-Object System.Drawing.Bitmap($w, $h)
    try {
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $hdc = $g.GetHdc()
        [WinShot]::PrintWindow($hWnd, $hdc, 2) | Out-Null
        $g.ReleaseHdc($hdc)
        $g.Dispose()
        $dir = Split-Path $path -Parent
        if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
        $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        [void]$script:Captures.Add(@{ Path = $path; W = $w; H = $h })
        return $true
    }
    finally { $bmp.Dispose() }
}

# ---------- checks ---------------------------------------------------------

function Assert-InsideScreen([string]$tag, [IntPtr]$hWnd) {
    $r = New-Object WinShot+RECT
    if (-not [WinShot]::GetWindowRect($hWnd, [ref]$r)) { Fail "$tag`: GetWindowRect failed"; return }
    $rect = New-Object System.Drawing.Rectangle($r.Left, $r.Top, ($r.Right - $r.Left), ($r.Bottom - $r.Top))
    if ($rect.Width -le 0 -or $rect.Height -le 0) { Fail "$tag`: empty window rect"; return }
    $inside = $false
    foreach ($s in [System.Windows.Forms.Screen]::AllScreens) {
        if ($s.WorkingArea.Contains($rect)) { $inside = $true; break }
    }
    if ($inside) { Pass "$tag inside screen ($($rect.Width)x$($rect.Height))" }
    else { Fail "$tag lies outside every work area: $rect" }

    # TST-03: the window must be on the *requested* monitor, not just any.
    if ($script:CheckSecondary) {
        $sc = [System.Windows.Forms.Screen]::FromHandle($hWnd)
        if ($null -ne $sc -and $sc.Primary) {
            Fail "$tag`: on primary monitor '$($sc.DeviceName)', expected the secondary screen (REFRAME_TEST_SCREEN=$Screen)"
        } elseif ($null -ne $sc) {
            Pass "$tag on secondary monitor $($sc.DeviceName)"
        }
    }

    # TST-03: report/enforce the DPI scale of the window.
    $dpi = 0
    try { $dpi = [WinShot]::GetDpiForWindow($hWnd) } catch { $dpi = 0 }
    if ($dpi -gt 0) {
        $scale = [int][Math]::Round(100.0 * $dpi / 96)
        if ($ExpectedScale -gt 0 -and $scale -ne $ExpectedScale) {
            Fail "$tag`: DPI is ${scale}%, expected ${ExpectedScale}%"
        } else {
            Pass "$tag DPI ${scale}%"
        }
    }
}

function New-IdCondition([string]$id) {
    New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
}

function Find-ById($root, [string]$id) {
    if ($null -eq $root) { return $null }
    $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-IdCondition $id))
}

function Assert-Controls($tag, $root, [string[]]$ids) {
    if ($null -eq $root) { Fail "$tag`: no window"; return }
    $win = $root.Current.BoundingRectangle
    foreach ($id in $ids) {
        $el = Find-ById $root $id
        if ($null -eq $el) { Fail "$tag`: control '$id' not found"; continue }
        if ($el.Current.IsOffscreen) { Fail "$tag`: control '$id' is offscreen"; continue }
        $b = $el.Current.BoundingRectangle
        if ($b.Width -le 0 -or $b.Height -le 0) { Fail "$tag`: control '$id' empty rect $b"; continue }
        if ($b.X -lt ($win.X - 1) -or $b.Y -lt ($win.Y - 1) -or
            ($b.X + $b.Width) -gt ($win.Right + 1) -or ($b.Y + $b.Height) -gt ($win.Bottom + 1)) {
            Fail "$tag`: control '$id' clipped ($b outside $win)"
            continue
        }
        Pass "$tag/$id"
    }
}

function Assert-ButtonNames($tag, $root) {
    if ($null -eq $root) { Fail "$tag`: no window"; return }
    $all = $root.FindAll(
        [System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.Condition]::TrueCondition)
    $visible = 0
    $unnamed = 0
    foreach ($e in $all) {
        if ($e.Current.ControlType.ProgrammaticName -ne 'ControlType.Button') { continue }
        if ($e.Current.IsOffscreen) { continue }
        $visible++
        if ([string]::IsNullOrWhiteSpace($e.Current.Name)) { $unnamed++ }
    }
    if ($unnamed -gt 0) { Fail "$tag`: $unnamed of $visible visible button(s) have no accessible name" }
    else { Pass "$tag`: $visible visible button(s) all expose a name" }
}

# ---------- process / window plumbing -------------------------------------

function Write-SandboxSettings([string]$dir, [string]$lang, [string]$theme) {
    # The app's profile folder: renamed WallLift -> Reframe in a155a5c -
    # writing to the old subdir meant the sandbox settings were never read
    # (first launch + OS-language override -> ru, and the dialog blocked
    # Start-App -> "main window did not appear").
    $wall = Join-Path $dir 'Reframe'
    if (-not (Test-Path $wall)) { New-Item -ItemType Directory -Force -Path $wall | Out-Null }
    $json = '{"schema_version":3,"language":"' + $lang + '","appearance_mode":"' + $theme + '"}'
    Set-Content -Path (Join-Path $wall 'settings.json') -Value $json -Encoding UTF8
}

function Start-App([string]$exe, [string]$appData) {
    $env:APPDATA = $appData
    $env:REFRAME_TEST_SCREEN = "$Screen"
    $p = Start-Process -FilePath $exe -PassThru
    $script:ProcessId = $p.Id
    for ($i = 0; $i -lt 40; $i++) {
        Start-Sleep -Milliseconds 250
        $p.Refresh()
        if ($p.MainWindowHandle -ne [IntPtr]::Zero) { return $p }
    }
    throw "main window did not appear within 10 s"
}

function Stop-App($p) {
    if ($null -ne $p) {
        try { $p.Refresh(); if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force } } catch { }
        Start-Sleep -Milliseconds 500
    }
    $env:APPDATA = $script:RealAppData
}

function Get-MainElement($p) {
    [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
}

# Visible top-level windows of our process (UIA control view skips hidden ones).
function Get-ProcessWindows() {
    if ($script:ProcessId -eq 0) { return @() }
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $script:ProcessId)
    return @($root.FindAll([System.Windows.Automation.TreeScope]::Children, $cond))
}

# The Window element that owns $el, skipping the main window ($exclude).
# UIA nests owned dialogs (Design/AI/Update) under their owner, not at root.
function Get-WindowElement($el, [IntPtr]$exclude) {
    $walker = [System.Windows.Automation.TreeWalker]::RawViewWalker
    $node = $el
    while ($null -ne $node) {
        if ($node.Current.ControlType.ProgrammaticName -eq 'ControlType.Window') {
            $h = [IntPtr]$node.Current.NativeWindowHandle
            if ($h -ne [IntPtr]::Zero -and $h -ne $exclude) { return $node }
        }
        try { $node = $walker.GetParent($node) } catch { $node = $null }
    }
    return $null
}

# One scan: does a window containing $probeId exist right now?
function Test-DialogOpen($main, [IntPtr]$mainHwnd, [string]$probeId) {
    foreach ($w in Get-ProcessWindows) {
        $h = [IntPtr]$w.Current.NativeWindowHandle
        if ($h -eq [IntPtr]::Zero -or $h -eq $mainHwnd) { continue }
        if ($null -ne (Find-ById $w $probeId)) { return $true }
    }
    if ($null -ne $main -and $null -ne (Find-ById $main $probeId)) { return $true }
    return $false
}

# Wait until the dialog with $probeId is open; returns its Window element.
function Wait-ForDialog($main, [IntPtr]$mainHwnd, [string]$probeId, [int]$ms) {
    $steps = [Math]::Max(1, [int]($ms / 200))
    for ($i = 0; $i -lt $steps; $i++) {
        if (Test-DialogOpen $main $mainHwnd $probeId) {
            foreach ($w in Get-ProcessWindows) {
                $h = [IntPtr]$w.Current.NativeWindowHandle
                if ($h -eq [IntPtr]::Zero -or $h -eq $mainHwnd) { continue }
                if ($null -ne (Find-ById $w $probeId)) { return $w }
            }
            $el = Find-ById $main $probeId
            if ($null -ne $el) {
                $win = Get-WindowElement $el $mainHwnd
                if ($null -ne $win) { return $win }
            }
        }
        Start-Sleep -Milliseconds 200
    }
    return $null
}

function Invoke-Element($el) {
    ($el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke()
}

# Open a dialog from a toolbar button, check it, screenshot it, close it.
# $probeId must be a control unique to the dialog (not present in the main window).
function Invoke-Dialog($main, [IntPtr]$mainHwnd, [string]$buttonId, [string]$probeId, [string]$closeId,
        [string]$shotPath, [string]$tag, [string[]]$controlIds) {
    $btn = Find-ById $main $buttonId
    if ($null -eq $btn) { Fail "$tag`: trigger '$buttonId' not found"; return }
    if ($btn.Current.IsOffscreen) {
        # Inline layout: the toolbar button is intentionally hidden.
        Pass "$tag`: skipped (inline AI layout)"
        return
    }
    try { Invoke-Element $btn }
    catch { Fail "$tag`: invoking '$buttonId' failed: $($_.Exception.Message)"; return }

    $dlg = Wait-ForDialog $main $mainHwnd $probeId 6000
    if ($null -eq $dlg) { Fail "$tag`: dialog did not open (probe '$probeId')"; return }
    Start-Sleep -Milliseconds 500

    $h = [IntPtr]$dlg.Current.NativeWindowHandle
    Assert-InsideScreen $tag $h
    Assert-Controls $tag $dlg $controlIds
    Assert-ButtonNames $tag $dlg
    Save-WindowShot $h $shotPath | Out-Null

    $close = Find-ById $dlg $closeId
    if ($null -eq $close) { Fail "$tag`: close control '$closeId' not found"; return }
    try { Invoke-Element $close } catch { }
    $closed = $false
    for ($i = 0; $i -lt 30; $i++) {
        Start-Sleep -Milliseconds 200
        if (-not (Test-DialogOpen $main $mainHwnd $probeId)) { $closed = $true; break }
    }
    if (-not $closed) { Fail "$tag`: dialog did not close" }
    Start-Sleep -Milliseconds 400
}

# ---------- baseline comparison --------------------------------------------

function Compare-ToBaseline() {
    if (-not (Test-Path $Baseline)) {
        Write-Host "No baseline at $Baseline - rerun with -UpdateBaseline." -ForegroundColor Yellow
        return
    }
    foreach ($cap in $script:Captures) {
        $name = Split-Path $cap.Path -Leaf
        $base = Join-Path $Baseline $name
        if (-not (Test-Path $base)) { Fail "baseline missing for $name (rerun with -UpdateBaseline)"; continue }

        $b = [System.Drawing.Bitmap]::FromFile($base)
        $a = [System.Drawing.Bitmap]::FromFile($cap.Path)
        try {
            if ($b.Width -ne $a.Width -or $b.Height -ne $a.Height) {
                Fail "$name geometry changed: $($b.Width)x$($b.Height) -> $($a.Width)x$($a.Height)"
                continue
            }

            # Compare a scaled copy: cheap, still catches layout/colour shifts.
            $sw = 160
            $sh = [Math]::Max(1, [int][Math]::Round(160.0 * $a.Height / [Math]::Max(1, $a.Width)))
            $sa = New-Object System.Drawing.Bitmap($sw, $sh)
            $sb = New-Object System.Drawing.Bitmap($sw, $sh)
            try {
                $ga = [System.Drawing.Graphics]::FromImage($sa)
                $ga.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $ga.DrawImage($a, 0, 0, $sw, $sh)
                $ga.Dispose()
                $gb = [System.Drawing.Graphics]::FromImage($sb)
                $gb.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $gb.DrawImage($b, 0, 0, $sw, $sh)
                $gb.Dispose()

                $rect = New-Object System.Drawing.Rectangle 0, 0, $sw, $sh
                $dA = $sa.LockBits($rect, 'ReadOnly', 'Format32bppArgb')
                $dB = $sb.LockBits($rect, 'ReadOnly', 'Format32bppArgb')
                try {
                    $len = [Math]::Abs($dA.Stride) * $sh
                    $ba = New-Object byte[] $len
                    $bb = New-Object byte[] $len
                    [System.Runtime.InteropServices.Marshal]::Copy($dA.Scan0, $ba, 0, $len)
                    [System.Runtime.InteropServices.Marshal]::Copy($dB.Scan0, $bb, 0, $len)
                    $sum = 0L
                    $total = 0L
                    for ($i = 0; $i -lt $len; $i += 8) {   # every other pixel
                        $sum += [Math]::Abs([int]$ba[$i] - [int]$bb[$i])
                        $sum += [Math]::Abs([int]$ba[$i + 1] - [int]$bb[$i + 1])
                        $sum += [Math]::Abs([int]$ba[$i + 2] - [int]$bb[$i + 2])
                        $total += 3
                    }
                    $avg = if ($total -gt 0) { $sum / [double]$total } else { 0.0 }
                    if ($avg -gt 8) {
                        Fail "$name pixel diff avg $([Math]::Round($avg, 1))/255 - inspect the screenshots"
                    } else {
                        Pass "$name matches baseline (avg diff $([Math]::Round($avg, 2)))"
                    }
                }
                finally { $sa.UnlockBits($dA); $sb.UnlockBits($dB) }
            }
            finally { $sa.Dispose(); $sb.Dispose() }
        }
        finally { $a.Dispose(); $b.Dispose() }
    }
}

# ---------- main -----------------------------------------------------------

Write-Host "WallLift P0 UI matrix (BLD-06)"
Write-Host "  exe    : $Exe"
Write-Host "  output : $OutRoot"
Write-Host "  screen : $Screen (REFRAME_TEST_SCREEN)"
if (-not (Test-Path $Exe)) { throw "Not found: $Exe - build first (dotnet build WallLift.sln -c Debug)" }

if (Test-Path $OutRoot) { Remove-Item -Recurse -Force $OutRoot }
New-Item -ItemType Directory -Force -Path $OutRoot | Out-Null

# --- 1. first launch -------------------------------------------------------
Write-Host "`n=== first launch ==="
$flData = Join-Path $env:TEMP ('wl_matrix_fl_' + [Guid]::NewGuid().ToString('N'))
$env:APPDATA = $flData
$env:REFRAME_TEST_SCREEN = "$Screen"
$flProcess = Start-Process -FilePath $Exe -PassThru
$script:ProcessId = $flProcess.Id
try {
    # The window exists before its UIA tree is populated - wait for the probe.
    $flWin = Wait-ForDialog $null ([IntPtr]::Zero) 'LanguageCombo' 10000
    if ($null -eq $flWin) {
        Fail 'first-launch: dialog did not appear (LanguageCombo never showed up)'
    } else {
        $flHwnd = [IntPtr]$flWin.Current.NativeWindowHandle
        Assert-InsideScreen 'first-launch' $flHwnd

        $combo = Find-ById $flWin 'LanguageCombo'
        if ([string]::IsNullOrWhiteSpace($combo.Current.Name)) {
            Fail 'first-launch: LanguageCombo has no accessible name'
        } else { Pass "first-launch: LanguageCombo name = '$($combo.Current.Name)'" }

        Assert-ButtonNames 'first-launch' $flWin
        Save-WindowShot $flHwnd (Join-Path $OutRoot 'first-launch.png') | Out-Null

        $ok = $null
        for ($i = 0; $i -lt 25 -and $null -eq $ok; $i++) {
            $ok = Find-ById $flWin 'OkButton'
            if ($null -eq $ok) { Start-Sleep -Milliseconds 200 }
        }
        if ($null -eq $ok) { Fail 'first-launch: OkButton not found' }
        else {
            try { Invoke-Element $ok } catch { Fail "first-launch: OK failed: $($_.Exception.Message)" }
            for ($i = 0; $i -lt 40; $i++) {
                Start-Sleep -Milliseconds 250
                $flProcess.Refresh()
                if ($flProcess.MainWindowHandle -ne [IntPtr]::Zero) { break }
            }
            if ($flProcess.MainWindowHandle -eq [IntPtr]::Zero) { Fail 'first-launch: main window never opened' }
            else { Pass 'first launch: main window opened after OK' }
        }
    }
}
finally { Stop-App $flProcess }

# --- 2. language x theme matrix -------------------------------------------

$cases = @(
    @{ Lang = 'en'; Theme = 'Light' },
    @{ Lang = 'en'; Theme = 'Dark' },
    @{ Lang = 'ru'; Theme = 'Light' },
    @{ Lang = 'ru'; Theme = 'Dark' }
)
$mainControls = @(
    'StartButton', 'LanguageCombo', 'DesignButton', 'UpdateButton', 'AiSettingsButton',
    'FolderBox', 'FormatCombo', 'QualityBox', 'OutputFolderBox', 'ResetButton', 'WorkersCombo'
)

foreach ($case in $cases) {
    $lang = $case.Lang
    $theme = $case.Theme
    $base0 = "$lang-$theme"
    Write-Host "`n=== $base0 ==="

    $data = Join-Path $env:TEMP ('wl_matrix_' + [Guid]::NewGuid().ToString('N'))
    Write-SandboxSettings $data $lang $theme

    $p = $null
    try {
        $p = Start-App $Exe $data
        Start-Sleep -Milliseconds 800
        $main = Get-MainElement $p
        $mh = [IntPtr]$p.MainWindowHandle

        $tag = "$base0-main"
        Assert-InsideScreen $tag $mh
        Assert-Controls $tag $main $mainControls
        Assert-ButtonNames $tag $main
        Save-WindowShot $mh (Join-Path $OutRoot "$tag.png") | Out-Null

        # the language selection must reflect the sandbox settings
        $combo = Find-ById $main 'LanguageCombo'
        if ($null -ne $combo) {
            try {
                $sel = $combo.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern)
                $items = $sel.Current.GetSelection()
                if ($items.Count -eq 0) { Fail "$tag`: language combo has no selection" }
                else {
                    $shown = $items[0].Current.Name
                    if ($shown -like "*($lang)") { Pass "$tag language = '$shown'" }
                    else { Fail "$tag language shows '$shown', expected '($lang)'" }
                }
            } catch { Fail "$tag`: language selection unreadable: $($_.Exception.Message)" }
        }

        Invoke-Dialog $main $mh 'DesignButton' 'CancelButton' 'CancelButton' `
            (Join-Path $OutRoot "$base0-design.png") "$base0-design" @('SaveButton', 'CancelButton')

        Invoke-Dialog $main $mh 'AiSettingsButton' 'CloseButton' 'CloseButton' `
            (Join-Path $OutRoot "$base0-ai.png") "$base0-ai" `
            @('CloseButton', 'VerifyButton', 'DownloadButton', 'AssetStatusText')

        Invoke-Dialog $main $mh 'UpdateButton' 'CurrentVersionText' 'CloseButton' `
            (Join-Path $OutRoot "$base0-update.png") "$base0-update" `
            @('CloseButton', 'CurrentVersionText')
    }
    finally { Stop-App $p }
}

# --- 3. warning dialogs (TST-03: error/warning UI) ------------------------

foreach ($lang in @('en', 'ru')) {
    $dlgTag = "dialog-warning-$lang"
    Write-Host "`n=== $dlgTag ==="

    $data = Join-Path $env:TEMP ('wl_matrix_dlg_' + [Guid]::NewGuid().ToString('N'))
    Write-SandboxSettings $data $lang 'Dark'

    $p = $null
    try {
        $p = Start-App $Exe $data
        Start-Sleep -Milliseconds 800
        $main = Get-MainElement $p
        $mh = [IntPtr]$p.MainWindowHandle

        # A non-existent source folder makes Start_Click show a warning
        # message dialog (settings.dialog.select_valid_folder).
        $folder = Find-ById $main 'FolderBox'
        if ($null -eq $folder) { Fail "${dlgTag}: FolderBox not found" }
        else {
            try {
                $vp = $folder.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
                $vp.SetValue('C:\__wl_matrix_missing_folder__')
            } catch { Fail "${dlgTag}: cannot set FolderBox: $($_.Exception.Message)" }
        }

        $start = Find-ById $main 'StartButton'
        if ($null -eq $start) { Fail "${dlgTag}: StartButton not found" }
        else {
            try { Invoke-Element $start } catch { Fail "${dlgTag}: start failed: $($_.Exception.Message)" }
        }

        $msg = Wait-ForDialog $main $mh 'MessageText' 6000
        if ($null -eq $msg) {
            Fail "${dlgTag}: message dialog did not open"
        } else {
            $h = [IntPtr]$msg.Current.NativeWindowHandle
            Assert-InsideScreen $dlgTag $h
            Assert-Controls $dlgTag $msg @('DialogTitle', 'MessageText', 'CloseButton')
            Assert-ButtonNames $dlgTag $msg

            $text = Find-ById $msg 'MessageText'
            $body = if ($text) { $text.Current.Name } else { '' }
            if ([string]::IsNullOrWhiteSpace($body)) {
                Fail "${dlgTag}: message body is empty"
            } else {
                $shown = $body.Substring(0, [Math]::Min(70, $body.Length))
                Pass "${dlgTag}: message = '$shown'"
            }

            Save-WindowShot $h (Join-Path $OutRoot "$dlgTag.png") | Out-Null

            $close = Find-ById $msg 'CloseButton'
            if ($null -eq $close) { Fail "${dlgTag}: CloseButton not found" }
            else {
                try { Invoke-Element $close } catch { }
                for ($i = 0; $i -lt 30; $i++) {
                    Start-Sleep -Milliseconds 200
                    if (-not (Test-DialogOpen $main $mh 'MessageText')) { break }
                }
                if (Test-DialogOpen $main $mh 'MessageText') { Fail "${dlgTag}: dialog did not close" }
                else { Pass "${dlgTag}: dialog closed" }
            }
        }
    }
    finally { Stop-App $p }
}

# --- 4. progress + compact -------------------------------------------------

if (-not $SkipProgress) {
    Write-Host "`n=== progress ==="
    $data = Join-Path $env:TEMP ('wl_matrix_prog_' + [Guid]::NewGuid().ToString('N'))
    Write-SandboxSettings $data 'en' 'Dark'

    $src = Join-Path $env:TEMP ('wl_matrix_src_' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $src | Out-Null
    $bmp = New-Object System.Drawing.Bitmap 64, 48
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::SteelBlue)
    $bmp.Save((Join-Path $src 'one.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose()
    $bmp.Dispose()

    $p = $null
    try {
        $p = Start-App $Exe $data
        Start-Sleep -Milliseconds 800
        $main = Get-MainElement $p
        $mh = [IntPtr]$p.MainWindowHandle

        $folder = Find-ById $main 'FolderBox'
        if ($null -eq $folder) { Fail 'progress: FolderBox not found' }
        else {
            try {
                $vp = $folder.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
                $vp.SetValue($src)
                Pass "progress: source = $src"
            } catch { Fail "progress: cannot set FolderBox: $($_.Exception.Message)" }
        }

        $start = Find-ById $main 'StartButton'
        if ($null -eq $start) { Fail 'progress: StartButton not found' }
        else {
            try { Invoke-Element $start } catch { Fail "progress: start failed: $($_.Exception.Message)" }
        }

        $prog = Wait-ForDialog $main $mh 'StateText' 8000
        if ($null -eq $prog) { Fail 'progress: window did not open (StateText never showed up)' }
        else {
            Start-Sleep -Milliseconds 1500
            $ph = [IntPtr]$prog.Current.NativeWindowHandle
            Assert-InsideScreen 'progress' $ph
            Assert-Controls 'progress' $prog @(
                'StateText', 'TotalText', 'CurrentFileText', 'TotalBar', 'CurrentBar',
                'PauseButton', 'CompactToggleButton')
            # Cancel is collapsed once the run finishes and Close appears instead.
            $cancel = Find-ById $prog 'CancelButton'
            $close = Find-ById $prog 'CloseButton'
            if ($null -eq $cancel -and $null -eq $close) {
                Fail 'progress: neither CancelButton nor CloseButton found'
            } else {
                Pass "progress: $(if ($null -ne $cancel) { 'CancelButton (running)' } else { 'CloseButton (finished)' })"
            }
            Assert-ButtonNames 'progress' $prog
            Save-WindowShot $ph (Join-Path $OutRoot 'progress.png') | Out-Null

            $toggle = Find-ById $prog 'CompactToggleButton'
            if ($null -eq $toggle) { Fail 'progress-compact: CompactToggleButton not found' }
            else {
                try { Invoke-Element $toggle } catch { Fail "progress-compact: toggle failed: $($_.Exception.Message)" }
                Start-Sleep -Milliseconds 1000

                $ph2 = [IntPtr]$prog.Current.NativeWindowHandle
                Assert-InsideScreen 'progress-compact' $ph2
                Assert-Controls 'progress-compact' $prog @(
                    'CompactFileText', 'CompactStateText', 'CompactProgressText', 'CompactBar', 'ExpandButton')
                Assert-ButtonNames 'progress-compact' $prog
                Save-WindowShot $ph2 (Join-Path $OutRoot 'progress-compact.png') | Out-Null
            }
        }
    }
    finally { Stop-App $p }

    # TST-03: a broken file must land in the error list (error UI coverage).
    Write-Host "`n=== progress-errors ==="
    $data = Join-Path $env:TEMP ('wl_matrix_err_' + [Guid]::NewGuid().ToString('N'))
    Write-SandboxSettings $data 'en' 'Light'

    $src = Join-Path $env:TEMP ('wl_matrix_errsrc_' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Force -Path $src | Out-Null
    $bmp = New-Object System.Drawing.Bitmap 32, 32
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::SeaGreen)
    $bmp.Save((Join-Path $src 'good.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose()
    $bmp.Dispose()
    # Supported extension, undecodable payload -> per-file error, not a crash.
    [System.IO.File]::WriteAllBytes((Join-Path $src 'bad.png'), [byte[]](1..12))

    $p = $null
    try {
        $p = Start-App $Exe $data
        Start-Sleep -Milliseconds 800
        $main = Get-MainElement $p
        $mh = [IntPtr]$p.MainWindowHandle

        $folder = Find-ById $main 'FolderBox'
        try {
            $vp = $folder.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
            $vp.SetValue($src)
        } catch { Fail "progress-errors: cannot set FolderBox: $($_.Exception.Message)" }

        $start = Find-ById $main 'StartButton'
        try { Invoke-Element $start } catch { Fail "progress-errors: start failed: $($_.Exception.Message)" }

        $prog = Wait-ForDialog $main $mh 'StateText' 8000
        if ($null -eq $prog) {
            Fail 'progress-errors: window did not open'
        } else {
            # Wait for the run to finish (CloseButton replaces Cancel).
            $finished = $false
            for ($i = 0; $i -lt 150; $i++) {
                Start-Sleep -Milliseconds 200
                if (Find-ById $prog 'CloseButton') { $finished = $true; break }
            }
            if (-not $finished) { Fail 'progress-errors: run did not finish within 30 s' }
            else { Pass 'progress-errors: run finished' }

            $errors = Find-ById $prog 'ErrorsBox'
            if ($null -eq $errors) {
                Fail 'progress-errors: ErrorsBox not found'
            } else {
                $count = 0
                try {
                    $items = $errors.FindAll(
                        [System.Windows.Automation.TreeScope]::Descendants,
                        (New-Object System.Windows.Automation.PropertyCondition(
                            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                            [System.Windows.Automation.ControlType]::ListItem)))
                    $count = $items.Count
                } catch { $count = -1 }
                if ($count -ge 1) { Pass "progress-errors: $count error item(s) listed" }
                else { Fail "progress-errors: ErrorsBox is empty (count=$count) after a broken file" }
            }

            $ph = [IntPtr]$prog.Current.NativeWindowHandle
            Assert-InsideScreen 'progress-errors' $ph
            Assert-ButtonNames 'progress-errors' $prog
            Save-WindowShot $ph (Join-Path $OutRoot 'progress-errors.png') | Out-Null
        }
    }
    finally { Stop-App $p }
}

# --- baseline + report -----------------------------------------------------

if ($UpdateBaseline) {
    if (Test-Path $Baseline) { Remove-Item -Recurse -Force $Baseline }
    New-Item -ItemType Directory -Force -Path $Baseline | Out-Null
    foreach ($cap in $script:Captures) {
        Copy-Item -Path $cap.Path -Destination (Join-Path $Baseline (Split-Path $cap.Path -Leaf)) -Force
    }
    Write-Host "`nBaseline updated: $($script:Captures.Count) screenshot(s) -> $Baseline" -ForegroundColor Green
} else {
    Compare-ToBaseline
}

Write-Host ""
Write-Host "Screenshots: $($script:Captures.Count) -> $OutRoot"
if ($script:Failures.Count -gt 0) {
    Write-Host "FAILED: $($script:Failures.Count) check(s)" -ForegroundColor Red
    foreach ($f in $script:Failures) { Write-Host "  - $f" -ForegroundColor Red }
    exit 1
}
Write-Host "ALL CHECKS PASSED" -ForegroundColor Green
exit 0
