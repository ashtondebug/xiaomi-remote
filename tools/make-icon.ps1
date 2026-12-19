# 生成应用图标 assets/app.ico（黑色遥控器造型 + 橙色电源键）
# 输出：assets/app.ico（16/32/48/64/256，PNG 压缩条目）与 assets/app-icon-preview.png（256 预览）
# 修改图标设计后重新运行本脚本即可，再重新发布三个 exe。
param()

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$root = Split-Path -Parent $PSScriptRoot
$assetsDir = Join-Path $root 'assets'
New-Item -ItemType Directory -Force -Path $assetsDir | Out-Null
$icoPath = Join-Path $assetsDir 'app.ico'
$previewPath = Join-Path $assetsDir 'app-icon-preview.png'

$orange = [System.Drawing.Color]::FromArgb(255, 255, 105, 0)   # #FF6900 小米橙
$bodyColor = [System.Drawing.Color]::FromArgb(255, 28, 28, 30) # 近黑机身
$sizes = @(16, 32, 48, 64, 256)

$blobs = New-Object System.Collections.Generic.List[byte[]]

foreach ($s in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap($s, $s, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    # 机身：竖向圆角矩形
    $w = [float]($s * 0.46)
    $h = [float]($s * 0.92)
    $x = [float](($s - $w) / 2)
    $y = [float](($s - $h) / 2)
    $corner = [float]([Math]::Max(1.0, $w * 0.30))

    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($x, $y, $corner * 2, $corner * 2, 180, 90)
    $path.AddArc($x + $w - $corner * 2, $y, $corner * 2, $corner * 2, 270, 90)
    $path.AddArc($x + $w - $corner * 2, $y + $h - $corner * 2, $corner * 2, $corner * 2, 0, 90)
    $path.AddArc($x, $y + $h - $corner * 2, $corner * 2, $corner * 2, 90, 90)
    $path.CloseFigure()
    $bodyBrush = New-Object System.Drawing.SolidBrush($bodyColor)
    $g.FillPath($bodyBrush, $path)

    # 电源键符号：橙色圆环（顶部开口）+ 竖线
    $cx = [float]($x + $w / 2)
    $cy = [float]($y + $h * 0.24)
    $rr = [float]($w * 0.19)
    $penW = [float]([Math]::Max(1.0, $s * 0.055))
    $pen = New-Object System.Drawing.Pen($orange, $penW)
    $pen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $pen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round

    $arcRect = New-Object System.Drawing.RectangleF(
        [float]($cx - $rr), [float]($cy - $rr), [float]($rr * 2), [float]($rr * 2))
    # 顶部开口约 70°（GDI+ 角度：0=右，顺时针；顶部=270°）
    $g.DrawArc($pen, $arcRect, [float]305, [float]290)
    $g.DrawLine($pen,
        [float]$cx, [float]($cy - $rr - $penW * 0.8),
        [float]$cx, [float]($cy - $rr * 0.15))

    $pen.Dispose()
    $bodyBrush.Dispose()
    $path.Dispose()

    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $blobs.Add($ms.ToArray())
    $ms.Dispose()
    $g.Dispose()
    $bmp.Dispose()
}

# ---- 组装 ICO（全部 PNG 条目，Windows 10/11 完全支持）----
$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter($out)
$bw.Write([uint16]0)            # reserved
$bw.Write([uint16]1)            # type: icon
$bw.Write([uint16]$sizes.Count) # count

$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { [byte]$sizes[$i] }
    $bw.Write([byte]$dim)              # width
    $bw.Write([byte]$dim)              # height
    $bw.Write([byte]0)                 # color count
    $bw.Write([byte]0)                 # reserved
    $bw.Write([uint16]1)               # planes
    $bw.Write([uint16]32)              # bpp
    $bw.Write([uint32]$blobs[$i].Length)
    $bw.Write([uint32]$offset)
    $offset += $blobs[$i].Length
}
foreach ($blob in $blobs) { $bw.Write($blob) }
$bw.Flush()
[System.IO.File]::WriteAllBytes($icoPath, $out.ToArray())
$bw.Dispose()
$out.Dispose()

# 预览（256 PNG）
[System.IO.File]::WriteAllBytes($previewPath, $blobs[$sizes.IndexOf(256)])

Write-Host "已生成: $icoPath"
Write-Host "预览:   $previewPath"
