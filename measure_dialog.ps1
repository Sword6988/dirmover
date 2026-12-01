#Requires -Version 5.1
# Measure dialog centering relative to the main window (numeric, no images).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class Win32Geom {
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  public struct RECT { public int Left, Top, Right, Bottom; }
}
'@
[Win32Geom]::SetProcessDPIAware() | Out-Null

function Find-ById([System.Windows.Automation.AutomationElement]$parent, [string]$id) {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $parent.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

Get-Process -Name 'UserDM' -ErrorAction SilentlyContinue | Stop-Process -Force
$exe = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) 'dist\UserDM.exe'
$proc = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 3
$proc.Refresh()
$hwnd = $proc.MainWindowHandle
if ($hwnd -eq [IntPtr]::Zero) { throw 'main window not found' }
$main = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)

$chk = Find-ById $main 'RecommendPathCheckBox'
$tp = $chk.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
if ($tp.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::On) { $tp.Toggle() }
Start-Sleep -Milliseconds 400
$combo = Find-ById $main 'DestinationCombo'
$vp = $combo.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
$vp.SetValue('Z:\Bad')
Start-Sleep -Milliseconds 400

$start = Find-ById $main 'StartTransferButton'
($start.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke()
Start-Sleep -Seconds 2

$winCond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Window)
$kids = $main.FindAll([System.Windows.Automation.TreeScope]::Children, $winCond)
$dlg = $null
foreach ($c in $kids) { if ($c.Current.BoundingRectangle.Width -gt 100) { $dlg = $c; break } }
if ($null -eq $dlg) { throw 'dialog not found' }

$mr = New-Object Win32Geom+RECT
[Win32Geom]::GetWindowRect($hwnd, [ref]$mr) | Out-Null
$dr = New-Object Win32Geom+RECT
$dhwnd = [IntPtr]$dlg.Current.NativeWindowHandle
if ($dhwnd -ne [IntPtr]::Zero) { [Win32Geom]::GetWindowRect($dhwnd, [ref]$dr) | Out-Null } else { throw 'dialog hwnd is zero' }

$mCx = ($mr.Left + $mr.Right) / 2.0; $mCy = ($mr.Top + $mr.Bottom) / 2.0
$dCx = ($dr.Left + $dr.Right) / 2.0; $dCy = ($dr.Top + $dr.Bottom) / 2.0
Write-Host ("MAIN  L={0} T={1} R={2} B={3}  center=({4},{5})" -f $mr.Left, $mr.Top, $mr.Right, $mr.Bottom, $mCx, $mCy)
Write-Host ("DIALOG L={0} T={1} R={2} B={3}  center=({4},{5})" -f $dr.Left, $dr.Top, $dr.Right, $dr.Bottom, $dCx, $dCy)
Write-Host ("OFFSET dx={0} dy={1} px  (main {2}x{3}, dialog {4}x{5})" -f ($dCx - $mCx), ($dCy - $mCy), ($mr.Right - $mr.Left), ($mr.Bottom - $mr.Top), ($dr.Right - $dr.Left), ($dr.Bottom - $dr.Top))

# also read the dialog message text
$textCond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Text)
$texts = $dlg.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCond)
foreach ($t in $texts) { Write-Host ('TEXT: ' + $t.Current.Name) }

$ok = Find-ById $dlg 'OkButton'
if ($ok -ne $null) { ($ok.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke() }
Start-Sleep -Milliseconds 600
$proc.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 1
if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force }
Get-Process -Name 'UserDM' -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host 'done'
