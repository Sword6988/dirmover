#Requires -Version 5.1
# Capture the failure dialog.
# Path used: set an INVALID destination in the combo, then click StartTransfer.
# DoTransfer aborts immediately on _destinationInvalid, so NO file/registry
# operation is executed. The error dialog is then captured and dismissed.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class Win32Cap {
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  public struct RECT { public int Left, Top, Right, Bottom; }
}
'@
[Win32Cap]::SetProcessDPIAware() | Out-Null
Add-Type -AssemblyName UIAutomationClient

Get-Process -Name 'UserDM' -ErrorAction SilentlyContinue | Stop-Process -Force

$projectDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $projectDir 'dist\UserDM.exe'
$previewDir = Join-Path (Split-Path -Parent $projectDir) 'analysis_output\ui_preview'

function Capture-Rect([System.Drawing.Rectangle]$rect, [string]$path) {
    $w = [int]$rect.Width; $h = [int]$rect.Height
    $bmp = New-Object System.Drawing.Bitmap($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($rect.X, $rect.Y, 0, 0, $bmp.Size)
    $g.Dispose()
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

function Find-Dialog([System.Diagnostics.Process]$p, [IntPtr]$mainHwnd) {
    $children = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
        [System.Windows.Automation.TreeScope]::Children,
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id)))
    foreach ($c in $children) {
        $h = $c.Current.NativeWindowHandle
        if ($h -ne 0 -and $h -ne $mainHwnd.ToInt64() -and $c.Current.BoundingRectangle.Width -gt 50) {
            return $c
        }
    }
    # owned windows are children of the owner element in the UIA tree
    $ownerElem = [System.Windows.Automation.AutomationElement]::FromHandle($mainHwnd)
    $winCond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Window)
    $kids = $ownerElem.FindAll([System.Windows.Automation.TreeScope]::Children, $winCond)
    foreach ($c in $kids) {
        $br = $c.Current.BoundingRectangle
        if ($br.Width -gt 100 -and $br.Height -gt 50) {
            return $c
        }
    }
    return $null
}

function Find-ById([System.Windows.Automation.AutomationElement]$parent, [string]$automationId) {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $automationId)
    return $parent.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

function Invoke-Child([System.Windows.Automation.AutomationElement]$parent, [string]$automationId) {
    $el = Find-ById $parent $automationId
    if ($null -eq $el) { return $false }
    ($el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke()
    return $true
}

$proc = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 3
$proc.Refresh()
$hwnd = $proc.MainWindowHandle
if ($hwnd -eq [IntPtr]::Zero) { throw 'main window not found' }
$mainElem = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)

# ---- uncheck "recommended path" so the combo becomes editable ----
$chk = Find-ById $mainElem 'RecommendPathCheckBox'
if ($null -eq $chk) { throw 'RecommendPathCheckBox not found' }
$tp = $chk.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
if ($tp.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::On) {
    $tp.Toggle()
}
Start-Sleep -Milliseconds 500
Write-Host 'recommended path unchecked'

# ---- put an invalid destination into the editable combo ----
$combo = Find-ById $mainElem 'DestinationCombo'
if ($null -eq $combo) { throw 'DestinationCombo not found' }
$set = $false
try {
    $vp = $combo.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $vp.SetValue('Z:\Bad')
    $set = $true
} catch {
    Write-Host ('ValuePattern failed: ' + $_.Exception.Message)
}
if (-not $set) {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Edit)
    $edit = $combo.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if ($null -eq $edit) { throw 'editable text box not found' }
    ($edit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)).SetValue('Z:\Bad')
    $set = $true
}
Write-Host 'invalid destination typed'
Start-Sleep -Milliseconds 600

# ---- click StartTransfer: aborts on invalid path, shows error dialog ----
if (-not (Invoke-Child $mainElem 'StartTransferButton')) { throw 'StartTransferButton not found' }
Start-Sleep -Seconds 2

$dlg = Find-Dialog $proc $hwnd
if ($null -eq $dlg) {
    # fallback: full screen shot for diagnosis
    $vs = [System.Windows.Forms.SystemInformation]::VirtualScreen
    Capture-Rect (New-Object System.Drawing.Rectangle($vs.X, $vs.Y, $vs.Width, $vs.Height)) `
        (Join-Path $previewDir 'faildialog_fullscreen.png')
    throw 'failure dialog not found'
}
$rd = $dlg.Current.BoundingRectangle
$drawRect = New-Object System.Drawing.Rectangle([int]$rd.X, [int]$rd.Y, [int]$rd.Width, [int]$rd.Height)
Capture-Rect $drawRect (Join-Path $previewDir 'faildialog_error.png')
Write-Host ('dialog captured: ' + $drawRect.Width + 'x' + $drawRect.Height)

# also grab a wider shot that includes the dialog on top of the main window
$r = New-Object Win32Cap+RECT
[Win32Cap]::GetWindowRect($hwnd, [ref]$r) | Out-Null
Capture-Rect (New-Object System.Drawing.Rectangle($r.Left, $r.Top, ($r.Right - $r.Left), ($r.Bottom - $r.Top))) `
    (Join-Path $previewDir 'faildialog_over_main.png')

if (-not (Invoke-Child $dlg 'OkButton')) { throw 'OkButton not found' }
Write-Host 'dialog dismissed'
Start-Sleep -Milliseconds 800

$proc.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 1
if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force }
Get-Process -Name 'UserDM' -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host 'done'
