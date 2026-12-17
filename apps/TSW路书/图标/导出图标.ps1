# 把 icon.svg（48 以上）和 icon-small.svg（32 以下）用 Edge 无头模式按各尺寸渲染成透明 PNG，再拼成多尺寸 app.ico
$ErrorActionPreference = 'Stop'
$dir = $PSScriptRoot
$edge = "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe"
$prof = Join-Path $env:TEMP 'tsw-icon-edge'
$png = Join-Path $dir 'png'
New-Item -ItemType Directory -Force $png | Out-Null
$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256
foreach ($s in $sizes) {
  $src = if ($s -le 32) { 'icon-small.svg' } else { 'icon.svg' }
  $html = Join-Path $png "r$s.html"
  $svgUrl = 'file:///' + (Join-Path $dir $src).Replace('\', '/')
  "<html><body style='margin:0;background:transparent'><img src='$svgUrl' width='$s' height='$s' style='display:block'></body></html>" | Set-Content $html -Encoding utf8
  $out = Join-Path $png "$s.png"
  & $edge --headless=new --disable-gpu --hide-scrollbars --force-device-scale-factor=1 --default-background-color=00000000 `
    --user-data-dir="$prof" --window-size="$s,$s" --screenshot="$out" ('file:///' + $html.Replace('\', '/')) 2>&1 | Out-Null
  Remove-Item $html
}

# ICO：每个尺寸一个 PNG 条目（Vista 起支持）
$entries = foreach ($s in $sizes) { ,[IO.File]::ReadAllBytes((Join-Path $png "$s.png")) }
$ms = [IO.MemoryStream]::new(); $w = [IO.BinaryWriter]::new($ms)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
  $s = $sizes[$i]; $b = $entries[$i]
  $w.Write([byte]($s % 256)); $w.Write([byte]($s % 256)); $w.Write([byte]0); $w.Write([byte]0)
  $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$b.Length); $w.Write([uint32]$offset)
  $offset += $b.Length
}
foreach ($b in $entries) { $w.Write($b) }
[IO.File]::WriteAllBytes((Join-Path $dir 'app.ico'), $ms.ToArray())
Write-Host "已生成 $(Join-Path $dir 'app.ico')（$($sizes -join ', ')）"
