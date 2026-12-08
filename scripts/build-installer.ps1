param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

# BLD-16: only Release is packable — the pubxml and the Inno script hardcode
# bin\Release (publish.ps1 enforces it with a clear error).
if ($Configuration -ne "Release") {
    throw "BLD-16: only -Configuration Release is supported — win-x64.pubxml and installer/WallLift.iss hardcode bin\Release."
}

$root = Split-Path -Parent $PSScriptRoot
$isccCandidates = @(
    "C:\Program Files\utils\Inno Setup 7\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup (ISCC.exe) not found." }

# BLD-15: a failed publish must stop the installer build (a native command
# does not throw on a non-zero exit code by itself).
& (Join-Path $root "scripts\publish.ps1") -Configuration $Configuration -Runtime "win-x64"
if ($LASTEXITCODE -ne 0) {
    throw "publish.ps1 failed with exit code $LASTEXITCODE"
}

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

# The UI must never ship without its language packs (a live install on
# 2026-12-08 had no lang\ folder and rendered raw keys). Fail early here.
$langFiles = @(Get-ChildItem (Join-Path $root "bin\$Configuration\net8.0-windows\publish\win-x64\lang") -Filter *.json -ErrorAction SilentlyContinue)
if ($langFiles.Count -lt 2) {
    throw "lang packs missing in the publish dir (found $($langFiles.Count) json, need 2) - run dotnet publish and check WallLift.csproj CopyToOutputDirectory"
}

Push-Location (Join-Path $root "installer")
try {
    & $iscc "/DMyAppVersion=$version" "WallLift.iss"
    # BLD-15: never print "Installer created" after a failed compile.
    if ($LASTEXITCODE -ne 0) {
        throw "ISCC failed with exit code $LASTEXITCODE"
    }
    # DOC-16: print the artifact's name, timestamp and hash so an old build
    # from installer\Output can never be mistaken for a fresh one.
    $out = Get-ChildItem (Join-Path $root "installer\Output\*-setup-windows-x64.exe") |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $out) { throw "DOC-16: ISCC reported success but no installer was produced" }
    $hash = (Get-FileHash -Path $out.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    Write-Host "Installer created in installer\Output"
    Write-Host "$($out.Name)  $($out.LastWriteTime.ToString('yyyy-MM-dd HH:mm'))  sha256=$hash"
}
finally {
    Pop-Location
}
