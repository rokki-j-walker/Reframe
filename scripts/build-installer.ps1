param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

# BLD-16: only Release is packable — the pubxml and the Inno script hardcode
# bin\Release (publish.ps1 enforces it with a clear error).
if ($Configuration -ne "Release") {
    throw "BLD-16: only -Configuration Release is supported — win-x64.pubxml, win-x64-no-dotnet.pubxml and installer/WallLift.iss hardcode bin\Release."
}

$root = Split-Path -Parent $PSScriptRoot
$isccCandidates = @(
    "C:\Program Files\utils\Inno Setup 7\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup (ISCC.exe) not found." }

# DOC-16: BLD-17 wired the csproj version into the CI build only, so a local
# run compiled the literal fallback in WallLift.iss and a stale artifact was
# indistinguishable from a fresh one. Pass the version explicitly here too.
[xml]$csproj = Get-Content (Join-Path $root "WallLift.csproj")
# DOC-16/BLD-17: InformationalVersion is the label the app shows and the
# one the release tag carries (0.1.6); prefer it over <Version> (they match
# today, but InformationalVersion may carry a suffix) and fall back to it.
$version = @($csproj.Project.PropertyGroup.InformationalVersion) |
    Where-Object { $_ } | Select-Object -First 1
if (-not $version) {
    $version = @($csproj.Project.PropertyGroup.Version) |
        Where-Object { $_ } | Select-Object -First 1
}
if (-not $version) {
    throw "Version not found in WallLift.csproj"
}
Write-Host "Installer version: $version"

# Two installers, one shared WallLift.iss:
#   Reframe-<v>-setup-windows-x64.exe             - self-contained, .NET inside
#                                                  (the default; this is the
#                                                  asset the updater takes)
#   Reframe-<v>-without-dotnet-setup-x64.exe      - framework-dependent, for
#                                                  machines that already have
#                                                  the .NET 8 desktop runtime
$fullSource = "win-x64"
$liteSource = "win-x64-no-dotnet"
$fullDir = "bin\$Configuration\net8.0-windows\publish\$fullSource"
$liteDir = "bin\$Configuration\net8.0-windows\publish\$liteSource"
$fullName = "Reframe-$version-setup-windows-x64"
$liteName = "Reframe-$version-without-dotnet-setup-x64"

# BLD-15: a failed publish must stop the installer build (a native command
# does not throw on a non-zero exit code by itself).
function Publish-Profile([string]$Runtime) {
    & (Join-Path $root "scripts\publish.ps1") -Configuration $Configuration -Runtime $Runtime
    if ($LASTEXITCODE -ne 0) {
        throw "publish.ps1 ($Runtime) failed with exit code $LASTEXITCODE"
    }
}

# The UI must never ship without its language packs (a live install on
# 2026-12-08 had no lang\ folder and rendered raw keys). Fail early here.
function Assert-LangPacks([string]$publishDir) {
    $langFiles = @(Get-ChildItem (Join-Path (Join-Path $root $publishDir) "lang") -Filter *.json -ErrorAction SilentlyContinue)
    if ($langFiles.Count -lt 2) {
        throw "lang packs missing in $publishDir (found $($langFiles.Count) json, need 2) - run dotnet publish and check WallLift.csproj CopyToOutputDirectory"
    }
}

Push-Location (Join-Path $root "installer")
try {
    # --- installer 1: self-contained (.NET inside) -----------------------
    Publish-Profile $fullSource
    Assert-LangPacks $fullDir
    & $iscc "/DMyAppVersion=$version" "/DOutputBase=$fullName" "WallLift.iss"
    if ($LASTEXITCODE -ne 0) { throw "ISCC (full) failed with exit code $LASTEXITCODE" }

    # --- installer 2: framework-dependent (no .NET inside) ---------------
    Publish-Profile $liteSource
    Assert-LangPacks $liteDir
    & $iscc "/DMyAppVersion=$version" "/DSourceDir=..\bin\Release\net8.0-windows\publish\$liteSource" "/DOutputBase=$liteName" "WallLift.iss"
    if ($LASTEXITCODE -ne 0) { throw "ISCC (without-dotnet) failed with exit code $LASTEXITCODE" }

    # DOC-16: print every artifact's name, timestamp and hash so an old build
    # from installer\Output can never be mistaken for a fresh one.
    $out = @(Get-ChildItem (Join-Path $root "installer\Output\Reframe-*.exe"))
    if ($out.Count -lt 2) { throw "DOC-16: expected 2 installers in installer\Output, found $($out.Count)" }
    Write-Host "Installers created in installer\Output"
    foreach ($f in ($out | Sort-Object Name)) {
        $hash = (Get-FileHash -Path $f.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        Write-Host "$($f.Name)  $($f.LastWriteTime.ToString('yyyy-MM-dd HH:mm'))  sha256=$hash"
    }
}
finally {
    Pop-Location
}
