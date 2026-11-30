param(
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$isccCandidates = @(
    "C:\Program Files\utils\Inno Setup 7\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup (ISCC.exe) not found." }

& (Join-Path $root "scripts\publish.ps1") -Configuration $Configuration -Runtime "win-x64"
Push-Location (Join-Path $root "installer")
try {
    & $iscc "WallLift.iss"
    Write-Host "Installer created in installer\Output"
}
finally {
    Pop-Location
}
