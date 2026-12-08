# Regenerate Assets/reframe.ico from the in-app title-bar glyph.
#
# Run:  pwsh scripts\make_icon.ps1
#
# Steps:
#   1) reflect MaterialDesignThemes.Wpf.dll (nuget cache): the internal
#      PackIconDataFactory dictionary PackIconKind -> SVG path, key "Wallpaper"
#      (the glyph drawn by MainWindow.xaml's title-bar PackIcon);
#   2) render 512x512 PNG: dark rounded tile (#1B1B1F = window background) +
#      glyph in #7AA7FF (= AppPrimaryBrush in the dark theme) - exactly what
#      the title bar shows;
#   3) python scripts\make_icon.py -> Assets/reframe.ico (7 frames) + preview.

$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $PSScriptRoot
$assets = Join-Path $root "Assets"
$nuget = Join-Path $env:USERPROFILE ".nuget\packages"

# --- 1. glyph path ---------------------------------------------------------
$mdDir = Join-Path $nuget "materialdesignthemes\5.4.0\lib"
$mdDll = Get-ChildItem $mdDir -Recurse -Filter MaterialDesignThemes.Wpf.dll -File |
    Where-Object FullName -match "net8\.0" | Select-Object -First 1
if (-not $mdDll) { throw "MaterialDesignThemes.Wpf.dll (net8) not found in $nuget" }
$colors = Get-ChildItem (Join-Path $nuget "materialdesigncolors") -Recurse -Filter MaterialDesignColors.dll -File -ErrorAction SilentlyContinue |
    Where-Object FullName -match "net8\.0" | Select-Object -First 1
$behav = Get-ChildItem (Join-Path $nuget "microsoft.xaml.behaviors.wpf") -Recurse -Filter Microsoft.Xaml.Behaviors.dll -File -ErrorAction SilentlyContinue |
    Where-Object FullName -match "net8|netstandard2" | Select-Object -First 1
# Pre-load dependencies explicitly (an AssemblyResolve *handler* re-entered
# PowerShell module discovery and blew the stack - do not add one).
foreach ($dll in @($colors, $behav)) { if ($dll) { [void][Reflection.Assembly]::LoadFrom($dll.FullName) } }
$asm = [Reflection.Assembly]::LoadFrom($mdDll.FullName)

$flags = [Reflection.BindingFlags]"NonPublic,Public,Static"
$packIcon = $asm.GetType("MaterialDesignThemes.Wpf.PackIcon")
$lazy = $packIcon.GetField("_dataIndex", $flags).GetValue($null)
$dict = $lazy.GetType().GetProperty("Value").GetValue($lazy, $null)
$kindT = $asm.GetType("MaterialDesignThemes.Wpf.PackIconKind")
$wallpaper = [Enum]::Parse($kindT, "Wallpaper")
$path = $dict[$wallpaper]
if ([string]::IsNullOrWhiteSpace($path)) { throw "Wallpaper glyph path not found" }

# --- 2. render the 512x512 source -----------------------------------------
Add-Type -AssemblyName PresentationCore
Add-Type -AssemblyName WindowsBase

$size = 512
$glyphPx = 330.0
$scale = $glyphPx / 24.0
$offset = ($size - $glyphPx) / 2.0

$geometry = [System.Windows.Media.Geometry]::Parse($path)
$visual = New-Object System.Windows.Media.DrawingVisual
$dc = $visual.RenderOpen()
$tile = New-Object System.Windows.Media.SolidColorBrush(
    [System.Windows.Media.Color]::FromRgb(0x1B, 0x1B, 0x1F))
$tile.Freeze()
$glyph = New-Object System.Windows.Media.SolidColorBrush(
    [System.Windows.Media.Color]::FromRgb(0x7A, 0xA7, 0xFF))
$glyph.Freeze()
$dc.DrawRoundedRectangle($tile, $null, (New-Object System.Windows.Rect(0, 0, $size, $size)), 112, 112)
$group = New-Object System.Windows.Media.TransformGroup
[void]$group.Children.Add((New-Object System.Windows.Media.ScaleTransform($scale, $scale)))
[void]$group.Children.Add((New-Object System.Windows.Media.TranslateTransform($offset, $offset)))
$dc.PushTransform($group)
$dc.DrawGeometry($glyph, $null, $geometry)
$dc.Pop()
$dc.Close()

$bitmap = New-Object System.Windows.Media.Imaging.RenderTargetBitmap(
    $size, $size, 96, 96, [System.Windows.Media.PixelFormats]::Pbgra32)
$bitmap.Render($visual)
$encoder = New-Object System.Windows.Media.Imaging.PngBitmapEncoder
[void]$encoder.Frames.Add([System.Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
$source = Join-Path $assets "reframe-source.png"
$stream = [System.IO.File]::Create($source)
$encoder.Save($stream)
$stream.Close()
Write-Host "source: $source"

# --- 3. the .ico ----------------------------------------------------------
$python = @(
    (Join-Path $env:LOCALAPPDATA "Programs\Python\Python313\python.exe")
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $python) { $python = "python" }
& $python (Join-Path $root "scripts\make_icon.py")
if ($LASTEXITCODE -ne 0) { throw "make_icon.py failed with exit code $LASTEXITCODE" }
