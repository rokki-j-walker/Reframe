param(
    [string]$Exe = "..\bin\Debug\net8.0-windows\WallLift.exe"
)

$ErrorActionPreference = "Stop"
Add-Type -AssemblyName UIAutomationClient

$exePath = Resolve-Path $Exe
$process = Start-Process -FilePath $exePath -PassThru
try {
    Start-Sleep -Seconds 4
    $process.Refresh()
    if ($process.MainWindowHandle -eq [IntPtr]::Zero) {
        throw "Main window did not appear."
    }

    $root = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
    if (-not $root) { throw "UI Automation could not attach to the main window." }

    $start = $root.FindFirst(
        [System.Windows.Automation.TreeScope]::Descendants,
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "StartButton")))

    if (-not $start) { throw "StartButton was not found." }
    Write-Host "PASS: main window opened, StartButton found."
}
finally {
    if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force }
}
