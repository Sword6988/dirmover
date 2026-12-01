#Requires -Version 5.1
# Verify the auto-run/auto-exit feature is gone:
# 1) launch normally -> must NOT auto-transfer and must NOT auto-exit after 8s
# 2) invalid destination + StartTransfer -> error dialog must still appear
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class Win32Nc {
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  public struct RECT { public int Left, Top, Right, Bottom; }
}
'@
[Win32Nc]::SetProcessDPIAware() | Out-Null

$projectDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $projectDir 'dist\UserDM.exe'
$previewDir = Join-Path (Split-Path -Parent $projectDir) 'analysis_output\ui_preview'

function Capture-Rect([System.Drawing.Rectangle]$rect, [string]$path) {
    $bmp = New-Object System.Drawing.Bitmap([int]$rect.Width, [int]$rect.Height)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($rect.X, $rect.Y, 0, 0, $bmp.Size)
    $g.Dispose()
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

function Find-ById([System.Windows.Automation.AutomationElement]$parent, [string]$id) {
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    return $parent.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}

# 异常/提前退出也要清场：残留的 UserDM 会占着全局单实例互斥量，让后续 GUI 脚本拿到空句柄。
trap {
    Get-Process -Name 'UserDM' -ErrorAction SilentlyContinue | Stop-Process -Force
    Write-Host ('ABORT: ' + $_.Exception.GetBaseException().Message)
    exit 1
}

# 反复杀到进程列表真的为空，再等全局互斥量释放：单次 Stop-Process 后进程仍在退出，
# 杀完立刻启动会撞上「已在运行」→ 新实例 exit 非 0，表现为「process exited unexpectedly」（误报）。
function Stop-AllUserDM {
    for ($k = 0; $k -lt 20; $k++) {
        $alive = @(Get-Process -Name 'UserDM' -ErrorAction SilentlyContinue)
        if ($alive.Count -eq 0) { break }
        $alive | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Milliseconds 200
    }
    Start-Sleep -Milliseconds 1200
}

Stop-AllUserDM

# ---- 1) launch -> must stay idle and alive ----
$proc = Start-Process -FilePath $exe -PassThru
$launchAt = Get-Date

# 轮询主窗口就绪（最多 15 秒），替代原来的定长 sleep 8 秒；三种失败形态分别报。
$hwnd = [IntPtr]::Zero
for ($i = 0; $i -lt 60; $i++) {
    Start-Sleep -Milliseconds 250
    if ($proc.HasExited) {
        Write-Host ("FAIL: process exited unexpectedly (launchPid={0}, 窗口就绪前退出)" -f $proc.Id)
        exit 1
    }
    try { $proc.Refresh(); $hwnd = $proc.MainWindowHandle } catch { $hwnd = [IntPtr]::Zero }
    if ($hwnd -ne [IntPtr]::Zero) { break }
}
if ($hwnd -eq [IntPtr]::Zero) {
    Write-Host ("FAIL: main window not ready within 15s (launchPid={0})" -f $proc.Id)
    exit 1
}

# 本条用例的本意是「启动后不得自动退出」：窗口就绪后补足到 8 秒再判定存活。
$elapsed = ((Get-Date) - $launchAt).TotalSeconds
if ($elapsed -lt 8) { Start-Sleep -Milliseconds ([int]((8 - $elapsed) * 1000)) }
$proc.Refresh()
Write-Host ("ALIVE_AFTER_8S = {0}" -f (-not $proc.HasExited))
if ($proc.HasExited) {
    Write-Host 'FAIL: process exited unexpectedly (8 秒内自行退出，自动退出逻辑未移除？)'
    exit 1
}
$main = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
Write-Host ('WINDOW_TITLE = ' + $main.Current.Name)

# 句柄非零 ≠ UIA 控件树就绪：FromHandle 之后 FindFirst 仍可能返回 null，
# 后面的 GetCurrentPattern 会抛 NullReferenceException 变成 ABORT 误报。
# 这里轮询到关键控件出现为止（最多 15 秒），失败形态照旧分开报。
$chk = $null
for ($i = 0; $i -lt 60; $i++) {
    $chk = Find-ById $main 'RecommendPathCheckBox'
    if ($null -ne $chk) { break }
    if ($proc.HasExited) { break }
    Start-Sleep -Milliseconds 250
}
if ($null -eq $chk) {
    if ($proc.HasExited) {
        Write-Host ("FAIL: process exited unexpectedly (控件就绪前退出, launchPid={0})" -f $proc.Id)
    } else {
        Write-Host 'FAIL: UI controls not ready within 15s (window exists but UIA tree is empty)'
    }
    exit 1
}

$r = New-Object Win32Nc+RECT
[Win32Nc]::GetWindowRect($hwnd, [ref]$r) | Out-Null
$mainRect = New-Object System.Drawing.Rectangle($r.Left, $r.Top, ($r.Right - $r.Left), ($r.Bottom - $r.Top))
Capture-Rect $mainRect (Join-Path $previewDir 'noauto_main.png')
Write-Host 'main captured'

# ---- 2) failure dialog must still work ----
$tp = $chk.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
if ($tp.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::On) { $tp.Toggle() }
Start-Sleep -Milliseconds 400
$combo = Find-ById $main 'DestinationCombo'
($combo.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)).SetValue('Z:\Bad')
Start-Sleep -Milliseconds 400
$start = Find-ById $main 'StartTransferButton'
($start.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke()

$winCond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Window)
# 轮询对话框出现（最多 15 秒）：原来固定 sleep 2 秒后只枚举一次，负载下会误报"未出现"。
$dlg = $null
for ($i = 0; $i -lt 60; $i++) {
    Start-Sleep -Milliseconds 250
    if ($proc.HasExited) { break }
    foreach ($c in $main.FindAll([System.Windows.Automation.TreeScope]::Children, $winCond)) {
        if ($c.Current.BoundingRectangle.Width -gt 100) { $dlg = $c; break }
    }
    if ($null -ne $dlg) { break }
}
if ($null -eq $dlg) {
    if ($proc.HasExited) {
        Write-Host 'FAIL: process exited unexpectedly (点击开始转移后进程退出，未见失败对话框)'
    } else {
        Write-Host 'FAIL: failure dialog not found within 15s after StartTransfer'
    }
    exit 1
}
$rd = $dlg.Current.BoundingRectangle
Capture-Rect (New-Object System.Drawing.Rectangle([int]$rd.X, [int]$rd.Y, [int]$rd.Width, [int]$rd.Height)) `
    (Join-Path $previewDir 'noauto_dialog.png')
$textCond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Text)
foreach ($t in $dlg.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCond)) {
    Write-Host ('DIALOG_TEXT: ' + $t.Current.Name)
}
$ok = Find-ById $dlg 'OkButton'
if ($ok -ne $null) { ($ok.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke() }
Start-Sleep -Milliseconds 600

$proc.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 1
if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force }
Get-Process -Name 'UserDM' -ErrorAction SilentlyContinue | Stop-Process -Force
Write-Host 'PASS'
