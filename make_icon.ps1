#Requires -Version 5.1
# 生成 Win11 风格「文件夹 + 转移箭头」多尺寸 ICO（16~256px，PNG 帧容器）。
# 输出: UserDM.Wpf\tips.ico 以及 analysis_output\ui_preview\icon_preview.png
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$projectDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$previewDir = Join-Path (Split-Path -Parent $projectDir) 'analysis_output\ui_preview'
if (-not (Test-Path $previewDir)) { New-Item -ItemType Directory -Path $previewDir | Out-Null }

function Draw-IconPng {
    param([int]$Size)

    $bmp = New-Object System.Drawing.Bitmap($Size, $Size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic

    $f = $Size / 256.0

    function New-RoundRectPath([single]$X, [single]$Y, [single]$W, [single]$H, [single]$R) {
        $p = New-Object System.Drawing.Drawing2D.GraphicsPath
        $d = $R * 2
        $p.AddArc($X, $Y, $d, $d, 180, 90)
        $p.AddArc($X + $W - $d, $Y, $d, $d, 270, 90)
        $p.AddArc($X + $W - $d, $Y + $H - $d, $d, $d, 0, 90)
        $p.AddArc($X, $Y + $H - $d, $d, $d, 90, 90)
        $p.CloseFigure()
        return $p
    }

    # ---- 文件夹背板（深蓝） ----
    $backGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.Point(0, 0)),
        (New-Object System.Drawing.Point(0, $Size)),
        [System.Drawing.Color]::FromArgb(255, 30, 96, 168),
        [System.Drawing.Color]::FromArgb(255, 12, 74, 140))
    $pBack = New-RoundRectPath (20*$f) (54*$f) (216*$f) (158*$f) (22*$f)
    $g.FillPath($backGrad, $pBack)
    # 左上折角标签
    $pTab = New-RoundRectPath (20*$f) (36*$f) (84*$f) (46*$f) (16*$f)
    $g.FillPath($backGrad, $pTab)

    # ---- 文件夹前板（亮蓝渐变） ----
    $frontGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.Point(0, (96*$f))),
        (New-Object System.Drawing.Point(0, (214*$f))),
        [System.Drawing.Color]::FromArgb(255, 72, 158, 230),
        [System.Drawing.Color]::FromArgb(255, 0, 103, 192))
    $pFront = New-RoundRectPath (20*$f) (94*$f) (216*$f) (118*$f) (22*$f)
    $g.FillPath($frontGrad, $pFront)

    # ---- 白色圆形徽章（右下） ----
    $cx = 172*$f; $cy = 152*$f; $r = 56*$f
    $shadow = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(60, 0, 40, 80))
    $g.FillEllipse($shadow, ($cx-$r+2*$f), ($cy-$r+3*$f), (2*$r), (2*$r))
    $white = New-Object System.Drawing.SolidBrush([System.Drawing.Color]::White)
    $g.FillEllipse($white, ($cx-$r), ($cy-$r), (2*$r), (2*$r))

    # ---- 徽章内的蓝色右向箭头 ----
    $blue = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 0, 103, 192))
    $shaftW = 16*$f; $shaftL = 44*$f
    $sx = $cx - $shaftL; $sy = $cy - $shaftW/2
    $g.FillRectangle($blue, $sx, $sy, ($shaftL + 6*$f), $shaftW)
    # 箭头头部（三角）
    $headL = 30*$f; $headH = 40*$f
    $tipX = $cx + 26*$f
    $p1 = [System.Drawing.PointF]::new($tipX, $cy)
    $p2 = [System.Drawing.PointF]::new($tipX - $headL, $cy - $headH/2)
    $p3 = [System.Drawing.PointF]::new($tipX - $headL, $cy + $headH/2)
    $pts = [System.Drawing.PointF[]]@($p1, $p2, $p3)
    $g.FillPolygon($blue, $pts)

    $g.Dispose()

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return $ms
}

$sizes = @(256, 128, 64, 48, 32, 24, 16)
$streams = @{}
foreach ($s in $sizes) { $streams[$s] = Draw-IconPng -Size $s }

# ---- 组装 ICO 容器（PNG 帧） ----
$icoMs = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($icoMs)
$bw.Write([UInt16]0)      # reserved
$bw.Write([UInt16]1)      # type: icon
$bw.Write([UInt16]$sizes.Count)

$offset = 6 + 16 * $sizes.Count
foreach ($s in $sizes) {
    $data = $streams[$s].ToArray()
    $wByte = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([Byte]$wByte)   # width (0 = 256)
    $bw.Write([Byte]$wByte)   # height
    $bw.Write([Byte]0)        # palette
    $bw.Write([Byte]0)        # reserved
    $bw.Write([UInt16]1)      # planes
    $bw.Write([UInt16]32)     # bpp
    $bw.Write([UInt32]$data.Length)
    $bw.Write([UInt32]$offset)
    $offset += $data.Length
}
foreach ($s in $sizes) {
    $bw.Write($streams[$s].ToArray())
    $streams[$s].Dispose()
}
$bw.Flush()

$icoPath = Join-Path $projectDir 'tips.ico'
[System.IO.File]::WriteAllBytes($icoPath, $icoMs.ToArray())
$bw.Dispose(); $icoMs.Dispose()

# ---- 输出 256px 预览 PNG ----
$streams2 = Draw-IconPng -Size 256
$previewPath = Join-Path $previewDir 'icon_preview.png'
[System.IO.File]::WriteAllBytes($previewPath, $streams2.ToArray())
$streams2.Dispose()

Write-Host "ICO:  $icoPath ($((Get-Item $icoPath).Length) bytes)"
Write-Host "预览: $previewPath"
