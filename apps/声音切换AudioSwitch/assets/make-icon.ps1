# 生成 exe 图标 assets\AudioSwitch.ico：靛蓝圆角方块 + 白色耳麦（Segoe Fluent Icons 字形）。
# ICO 里直接放 PNG（Vista 起支持），多尺寸保证任务栏设置、资源管理器里都清晰。
param([string]$Out = (Join-Path $PSScriptRoot 'AudioSwitch.ico'))
Add-Type -AssemblyName System.Drawing
$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$pngs = foreach ($n in $sizes) {
    $bmp = New-Object System.Drawing.Bitmap $n, $n
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $inset = [math]::Max(0.5, $n * 0.03); $r = $n * 0.23; $s = $n - 2 * $inset
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($inset, $inset, 2*$r, 2*$r, 180, 90); $path.AddArc($inset + $s - 2*$r, $inset, 2*$r, 2*$r, 270, 90)
    $path.AddArc($inset + $s - 2*$r, $inset + $s - 2*$r, 2*$r, 2*$r, 0, 90); $path.AddArc($inset, $inset + $s - 2*$r, 2*$r, 2*$r, 90, 90)
    $path.CloseFigure()
    $rect = New-Object System.Drawing.RectangleF 0, 0, $n, $n
    $fill = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(0x6E, 0x6C, 0xE8)), ([System.Drawing.Color]::FromArgb(0x4B, 0x49, 0xC9)), 90
    $g.FillPath($fill, $path)
    $font = New-Object System.Drawing.Font 'Segoe Fluent Icons', ($n * 0.62), ([System.Drawing.FontStyle]::Regular), ([System.Drawing.GraphicsUnit]::Pixel)
    $sf = New-Object System.Drawing.StringFormat ([System.Drawing.StringFormat]::GenericTypographic)
    $sf.Alignment = 'Center'; $sf.LineAlignment = 'Center'
    $g.DrawString([string][char]0xE95B, $font, [System.Drawing.Brushes]::White, $rect, $sf)
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    , $ms.ToArray()
}
$fs = [System.IO.File]::Create($Out)
$w = New-Object System.IO.BinaryWriter $fs
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $n = $sizes[$i]; $b = if ($n -ge 256) { 0 } else { $n }
    $w.Write([byte]$b); $w.Write([byte]$b); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
Write-Host "已生成 $Out"
