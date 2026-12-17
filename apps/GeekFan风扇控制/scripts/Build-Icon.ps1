<#
  Renders the GeekFan app icon (blue rounded square, white four-blade fan) into a multi-size .ico.
  Geometry matches Glyphs.DrawFan in GeekFan.App.
#>
param(
    [string]$Output = (Join-Path $PSScriptRoot '..\src\GeekFan.App\Assets\GeekFan.ico'),
    [string]$PreviewPng = (Join-Path $PSScriptRoot '..\src\GeekFan.App\Assets\GeekFan-256.png')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function Get-Point([double]$cx, [double]$cy, [double]$radius, [double]$r, [double]$degrees) {
    $rad = ($degrees - 90) * [Math]::PI / 180
    [System.Drawing.PointF]::new([float]($cx + $r * $radius * [Math]::Cos($rad)), [float]($cy + $r * $radius * [Math]::Sin($rad)))
}

function New-IconBitmap([int]$size) {
    $bitmap = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bitmap)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    # Rounded square (continuous-corner approximation).
    $inset = [Math]::Max(0.5, $size * 0.04)
    $box = $size - 2 * $inset
    $corner = $box * 0.45
    $square = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $square.AddArc($inset, $inset, $corner, $corner, 180, 90)
    $square.AddArc($inset + $box - $corner, $inset, $corner, $corner, 270, 90)
    $square.AddArc($inset + $box - $corner, $inset + $box - $corner, $corner, $corner, 0, 90)
    $square.AddArc($inset, $inset + $box - $corner, $corner, $corner, 90, 90)
    $square.CloseFigure()
    $blue = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(255, 0, 122, 255))
    $g.FillPath($blue, $square)

    $cx = $size / 2; $cy = $size / 2; $radius = $box * 0.34
    $fan = [System.Drawing.Drawing2D.GraphicsPath]::new()
    foreach ($blade in 0..3) {
        $a = $blade * 90
        $fan.StartFigure()
        $fan.AddBezier((Get-Point $cx $cy $radius 0.12 ($a - 40)), (Get-Point $cx $cy $radius 0.62 ($a - 44)), (Get-Point $cx $cy $radius 1.02 ($a - 14)), (Get-Point $cx $cy $radius 0.97 ($a + 22)))
        $fan.AddBezier((Get-Point $cx $cy $radius 0.97 ($a + 22)), (Get-Point $cx $cy $radius 0.78 ($a + 34)), (Get-Point $cx $cy $radius 0.42 ($a + 14)), (Get-Point $cx $cy $radius 0.12 ($a + 40)))
        $fan.CloseFigure()
    }
    $white = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::White)
    $g.FillPath($white, $fan)
    $hub = $radius * 0.2
    $g.FillEllipse($white, [float]($cx - $hub), [float]($cy - $hub), [float]($hub * 2), [float]($hub * 2))

    $g.Dispose(); $blue.Dispose(); $white.Dispose(); $square.Dispose(); $fan.Dispose()
    return $bitmap
}

New-Item -ItemType Directory -Force (Split-Path $Output -Parent), (Split-Path $PreviewPng -Parent) | Out-Null
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$frames = foreach ($size in $sizes) {
    $bitmap = New-IconBitmap $size
    $memory = [System.IO.MemoryStream]::new()
    $bitmap.Save($memory, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($size -eq 256) { $bitmap.Save($PreviewPng, [System.Drawing.Imaging.ImageFormat]::Png) }
    $bitmap.Dispose()
    [pscustomobject]@{ Size = $size; Bytes = $memory.ToArray() }
    $memory.Dispose()
}

New-Item -ItemType Directory -Force (Split-Path $Output -Parent) | Out-Null
$file = [System.IO.File]::Create($Output)
$writer = [System.IO.BinaryWriter]::new($file)
try {
    $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$frames.Count)
    $offset = 6 + 16 * $frames.Count
    foreach ($frame in $frames) {
        $dimension = if ($frame.Size -ge 256) { 0 } else { $frame.Size }
        $writer.Write([byte]$dimension); $writer.Write([byte]$dimension)
        $writer.Write([byte]0); $writer.Write([byte]0)
        $writer.Write([uint16]1); $writer.Write([uint16]32)
        $writer.Write([uint32]$frame.Bytes.Length); $writer.Write([uint32]$offset)
        $offset += $frame.Bytes.Length
    }
    foreach ($frame in $frames) { $writer.Write([byte[]]$frame.Bytes) }
}
finally {
    $writer.Dispose(); $file.Dispose()
}
Write-Output "Icon written: $Output"
