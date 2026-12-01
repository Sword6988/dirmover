#Requires -Version 5.1
# Verify actual window text via UIAutomation (no screenshot needed).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

Get-Process -Name 'UserDM' -ErrorAction SilentlyContinue | Stop-Process -Force
$projectDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$proc = Start-Process -FilePath (Join-Path $projectDir 'dist\UserDM.exe') -PassThru
Start-Sleep -Seconds 3
$hwnd = $proc.MainWindowHandle
if ($hwnd -eq [IntPtr]::Zero) { throw 'main window not found' }
$root = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
Write-Host ('Window title: [' + $root.Current.Name + ']')
$all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
    [System.Windows.Automation.Condition]::TrueCondition)
foreach ($e in $all) {
    $n = $e.Current.Name
    if ($n -and $n.Length -lt 60) {
        Write-Host ('  [' + $e.Current.ControlType.ProgrammaticName + '] ' + $n)
    }
}
$proc.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 1
if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force }
