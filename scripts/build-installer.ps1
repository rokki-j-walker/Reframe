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

Push-Location (Join-Path $root "installer")
try {
    & $iscc "WallLift.iss"
    # BLD-15: never print "Installer created" after a failed compile.
    if ($LASTEXITCODE -ne 0) {
        throw "ISCC failed with exit code $LASTEXITCODE"
    }
    Write-Host "Installer created in installer\Output"
}
finally {
    Pop-Location
}
