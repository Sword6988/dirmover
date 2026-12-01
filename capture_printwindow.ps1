#Requires -Version 5.1
# Capture a window's own content via PrintWindow (works even when occluded).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class Win32Pw {
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint flags);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  public struct RECT { public int Left, Top, Right, Bottom; }
}
'@
[Win32Pw]::SetProcessDPIAware() | Out-Null

$projectDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $projectDir 'dist\UserDM.exe'
$previewDir = Join-Path (Split-Path -Parent $projectDir) 'analysis_output\ui_preview'
$tag = $args[0]
if ([string]::IsNullOrEmpty($tag)) { $tag = 'pw' }

Get-Process -Name 'UserDM' -ErrorAction SilentlyContinue | Stop-Process -Force
$proc = Start-Process -FilePath $exe -PassThru
Start-Sleep -Seconds 3
$proc.Refresh()
$hwnd = $proc.MainWindowHandle
if ($hwnd -eq [IntPtr]::Zero) { throw 'main window not found' }

$r = New-Object Win32Pw+RECT
[Win32Pw]::GetWindowRect($hwnd, [ref]$r) | Out-Null
$w = $r.Right - $r.Left; $h = $r.Bottom - $r.Top
$bmp = New-Object System.Drawing.Bitmap($w, $h)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
$ok = [Win32Pw]::PrintWindow($hwnd, $hdc, 2)
$g.ReleaseHdc($hdc)
$g.Dispose()
$path = Join-Path $previewDir ($tag + '_' + (Get-Date -Format 'HHmmss') + '.png')
$bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
Write-Host ('PRINTWINDOW_OK=' + $ok)
Write-Host ('SAVED=' + $path)

$proc.CloseMainWindow() | Out-Null
Start-Sleep -Seconds 1
if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force }
Get-Process -Name 'UserDM' -ErrorAction SilentlyContinue | Stop-Process -Force
