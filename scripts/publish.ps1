param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"

# BLD-16: win-x64.pubxml and installer/WallLift.iss hardcode bin\Release —
# publishing any other configuration would silently pack (or worse, ship)
# bits from a different configuration than requested.
if ($Configuration -ne "Release") {
    throw "BLD-16: only -Configuration Release is supported — Properties/PublishProfiles/win-x64.pubxml and installer/WallLift.iss hardcode bin\Release."
}

$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    dotnet publish "WallLift.csproj" -c $Configuration -p:PublishProfile=$Runtime
    # BLD-15: $ErrorActionPreference does not catch native exit codes.
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE"
    }
    Write-Host "Published to bin\$Configuration\net8.0-windows\publish\$Runtime"
}
finally {
    Pop-Location
}
