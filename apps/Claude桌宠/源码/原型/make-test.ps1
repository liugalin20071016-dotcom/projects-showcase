param([string]$In, [string]$Out)
$d = Split-Path -Parent $MyInvocation.MyCommand.Path
$w = Get-Content -Raw -Encoding UTF8 (Join-Path $d $In)
$page = @"
<!doctype html><html><head><meta charset="utf-8"><style>:root{--text-secondary:#666}body{margin:0;padding:20px;background:#f5f3ee;font-family:sans-serif}.sr-only{position:absolute;width:1px;height:1px;overflow:hidden;clip:rect(0,0,0,0)}</style></head><body>
$w
</body></html>
"@
Set-Content -Encoding UTF8 -Path (Join-Path $d $Out) -Value $page
