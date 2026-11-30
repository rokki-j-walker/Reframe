param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    dotnet publish "WallLift.csproj" -c $Configuration -p:PublishProfile=$Runtime
    Write-Host "Published to bin\$Configuration\net8.0-windows\publish\$Runtime"
}
finally {
    Pop-Location
}
