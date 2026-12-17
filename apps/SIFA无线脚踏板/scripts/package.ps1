# SIFA Wireless - 把源码、固件产物、网页构建、设计文件、文档和日志打成一个 ZIP（可重复执行）。
# 先跑 test-host.ps1、build-firmware.ps1 和 web 的 npm run build，再运行本脚本。
param([string]$Version = '0.9.0')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$root = Split-Path $PSScriptRoot -Parent
$zipPath = Join-Path $root "release\SIFA-Wireless-v$Version.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath }

$skipDir = '\\(build|node_modules|\.git|\.claude|__pycache__)\\'
$files = Get-ChildItem $root -Recurse -File | Where-Object {
    $rel = $_.FullName.Substring($root.Length)
    -not ($rel -match $skipDir) -and
    -not ($_.Extension -in '.exe', '.pdb', '.zip' -and $rel -notmatch '^\\(release\\firmware|hardware\\pcb\\output\\jlc)\\') -and
    -not ($rel -match '^\\release\\SIFA-Wireless-v')
}
$zip = [IO.Compression.ZipFile]::Open($zipPath, 'Create')
try {
    foreach ($f in $files) {
        $entry = $f.FullName.Substring($root.Length + 1).Replace('\', '/')
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $f.FullName, $entry, 'Optimal')
    }
} finally { $zip.Dispose() }
$hash = (Get-FileHash $zipPath -Algorithm SHA256).Hash.ToLower()
"$hash  $(Split-Path $zipPath -Leaf)" | Set-Content -Encoding ascii (Join-Path $root "release\SIFA-Wireless-v$Version.zip.sha256")
Write-Host "$zipPath  $($files.Count) 个文件  $((Get-Item $zipPath).Length) 字节"
Write-Host "SHA-256 $hash"
