#Requires -Version 5.1
# Run dist\UserDM.exe, capture main window, invoke RestoreButton via UIA.
# The first dialog is the desktop-location warning (app runs on desktop);
# click Yes, capture the question-styled restore confirm dialog, then click
# No to cancel (no restore executed).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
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

# find a top-level window of the process that is not the main window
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
    return $null
}

function Invoke-Child([System.Windows.Automation.AutomationElement]$parent, [string]$automationId) {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $automationId)
    $el = $parent.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if ($null -eq $el) { return $false }
    ($el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke()
    return $true
}

$proc = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 3
$proc.Refresh()
$hwnd = $proc.MainWindowHandle
if ($hwnd -eq [IntPtr]::Zero) { throw 'main window not found' }

# ---- main window ----
$r = New-Object Win32Cap+RECT
[Win32Cap]::GetWindowRect($hwnd, [ref]$r) | Out-Null
$mainRect = New-Object System.Drawing.Rectangle($r.Left, $r.Top, ($r.Right - $r.Left), ($r.Bottom - $r.Top))
Capture-Rect $mainRect (Join-Path $previewDir 'redesign_main.png')
$stampPath = Join-Path $previewDir ('main_' + (Get-Date -Format 'HHmmss') + '.png')
Capture-Rect $mainRect $stampPath
Write-Host 'main captured'

$mainElem = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
if (-not (Invoke-Child $mainElem 'RestoreButton')) { throw 'restore button not found' }
Start-Sleep -Seconds 2

# ---- dialog 1: desktop warning -> click Yes ----
$dlg = Find-Dialog $proc $hwnd
if ($null -eq $dlg) { throw 'warning dialog not found' }
$rd = $dlg.Current.BoundingRectangle
$drawRect = New-Object System.Drawing.Rectangle([int]$rd.X, [int]$rd.Y, [int]$rd.Width, [int]$rd.Height)
Capture-Rect $drawRect (Join-Path $previewDir 'redesign_dialog_warning.png')
Write-Host 'warning dialog captured'
if (-not (Invoke-Child $dlg 'YesButton')) { throw 'YesButton not found' }
Start-Sleep -Seconds 2

# ---- dialog 2: restore confirm (question) -> capture, click No ----
$dlg2 = Find-Dialog $proc $hwnd
if ($null -eq $dlg2) { throw 'confirm dialog not found' }
$rd2 = $dlg2.Current.BoundingRectangle
$drawRect2 = New-Object System.Drawing.Rectangle([int]$rd2.X, [int]$rd2.Y, [int]$rd2.Width, [int]$rd2.Height)
Capture-Rect $drawRect2 (Join-Path $previewDir 'redesign_dialog_question.png')
Write-Host 'question dialog captured'
if (-not (Invoke-Child $dlg2 'NoButton')) { throw 'NoButton not found' }
Write-Host 'clicked No, nothing restored'
Start-Sleep -Milliseconds 800

# ---- close app ----
$proc.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 1
if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force }
Write-Host 'done'
