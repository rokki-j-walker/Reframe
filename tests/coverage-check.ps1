<#
  TST-07: coverage gate for the classes the audit called out as untested.

  Tooling note: coverlet could not be used in this repository -
    * coverlet.collector is rejected by VSTest ("datacollector with the
      friendly name XPlat Code Coverage not found"; the in-proc loader then
      fails with 'Path "coverlet.collector.dll" is not an absolute path'),
    * coverlet.msbuild loads but cannot instrument a WPF assembly
      ("Unable to instrument module ... Failed to resolve assembly:
      PresentationFramework"), so it reports 0 classes.
  dotnet-coverage (Microsoft, native instrumentation) works and produces the
  same cobertura format, so the gate below parses that.

  Modes:
    tests/coverage-check.ps1 [-Configuration Release]
        runs `dotnet-coverage collect ... dotnet test ...` into a temp
        directory and enforces the per-class thresholds.
    tests/coverage-check.ps1 -ResultsDir <dir>
        only parses an existing coverage.cobertura.xml (no second test run).

  Exit code 0 = every class is at or above its threshold, 1 otherwise.
#>
param(
    [string]$ResultsDir,
    [string]$Configuration = "Debug",
    [string]$ToolPath = "dotnet-coverage"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$testProject = Join-Path $root "WallLift.Tests\WallLift.Tests.csproj"

# Per-class line-coverage thresholds. Each value is a measured baseline
# rounded down — the point of a gate is to never go back, so raise them as
# suites grow:
#   2026-12-08 (gate introduced):  SettingsStorage 76.6%, SingleInstance 100%,
#                                  LogService 48.0%
#   2026-12-08 (LogServiceTests landed with REL-33/34): LogService 71.7% -> 65%
#   2026-12-08 (SEC-18 rewrote SingleInstanceService: 6 -> 138 lines):
#        measured 85.5% after adding the missing "fresh name" test; the 10
#        uncovered lines are the DACL-construction fallback (needs an injected
#        ACL failure) and the AbandonedMutexException takeover (needs killing
#        the owning process) — both documented in todo#SEC-18.
$targets = [ordered]@{
    "WallLift.Services.SettingsStorage"      = 0.70
    "WallLift.Services.SingleInstanceService" = 0.80
    "WallLift.Services.LogService"           = 0.65
}

if (-not $ResultsDir) {
    if (-not (Get-Command $ToolPath -ErrorAction SilentlyContinue)) {
        Write-Host "dotnet-coverage is not installed - run:" -ForegroundColor Yellow
        Write-Host "  dotnet tool install --global dotnet-coverage" -ForegroundColor Yellow
        exit 2
    }

    $ResultsDir = Join-Path ([System.IO.Path]::GetTempPath()) `
        ("walllift-coverage-" + [Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Force -Path $ResultsDir | Out-Null
    $reportPath = Join-Path $ResultsDir "coverage.cobertura.xml"

    & $ToolPath collect -f cobertura -o $reportPath dotnet test $testProject -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw "dotnet test failed with exit code $LASTEXITCODE" }
}

$report = Get-ChildItem -Path $ResultsDir -Recurse -Filter "*.cobertura.xml" |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
if (-not $report) { throw "no *.cobertura.xml found under $ResultsDir" }

[xml]$xml = Get-Content $report.FullName -Raw
$failures = @()

foreach ($target in $targets.Keys) {
    $threshold = $targets[$target]
    $classNode = $xml.SelectNodes("//class[@name='$target']") | Select-Object -First 1
    if (-not $classNode) {
        $failures += "$target : not present in the coverage report"
        continue
    }

    # coverlet/dotnet-coverage emit <line> elements under <method>.
    $total = 0
    $covered = 0
    foreach ($line in $classNode.SelectNodes(".//line")) {
        $total++
        if ([int]$line.hits -gt 0) { $covered++ }
    }

    if ($total -eq 0) {
        $failures += "$target : no lines recorded (assembly not instrumented?)"
        continue
    }

    $rate = [math]::Round($covered / $total, 4)
    $status = if ($rate -ge $threshold) { "ok  " } else { "FAIL" }
    Write-Host ("{0} {1} {2}/{3} = {4:P1} (threshold {5:P0})" -f `
        $status, $target, $covered, $total, $rate, $threshold)
    if ($rate -lt $threshold) { $failures += "$target : $rate < $threshold" }
}

Write-Host "Coverage report: $($report.FullName)"

if ($failures.Count -gt 0) {
    Write-Host ""
    $failures | ForEach-Object { Write-Host "FAIL $_" -ForegroundColor Red }
    exit 1
}

Write-Host "COVERAGE OK" -ForegroundColor Green
exit 0
