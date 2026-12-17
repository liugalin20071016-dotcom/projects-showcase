# 打包"家用版"（给妈妈用）：自带 .NET 运行时，没有 Claude Code 联动，老电脑省电渲染。
# 输出：应用文件夹\给妈妈的版本\Claude桌宠\  和同目录下的 Claude桌宠-给妈妈.zip（发微信 / U 盘拷过去都行）
# 用法：在 PowerShell 里运行  .\build-family.ps1
$ErrorActionPreference = 'Stop'

$src  = $PSScriptRoot
$app  = Split-Path $src -Parent
$proj = Join-Path $src 'src\ClaudePet\ClaudePet.csproj'
$tmp  = Join-Path $env:TEMP 'ClaudePet-family-publish'
$outRoot = Join-Path $app '给妈妈的版本'
$out  = Join-Path $outRoot 'Claude桌宠'
$zip  = Join-Path $outRoot 'Claude桌宠-给妈妈.zip'

if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
# 家用版用单独的中间目录，免得和自用版的编译结果混在一起
dotnet publish $proj -c Release -o $tmp -nologo -p:Edition=Family -p:IntermediateOutputPath=obj\family\ -p:OutDir=bin\family\
if ($LASTEXITCODE -ne 0) { throw "编译失败" }

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory -Force $out | Out-Null
Copy-Item (Join-Path $tmp 'ClaudePet.exe') $out
Copy-Item (Join-Path $tmp 'ui') (Join-Path $out 'ui') -Recurse
Copy-Item (Join-Path $src '家用版\使用说明.txt') $out
Copy-Item (Join-Path $src '家用版\卸载.cmd') $out
Remove-Item $tmp -Recurse -Force

if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $out -DestinationPath $zip -CompressionLevel Optimal

$size = '{0:N1} MB' -f ((Get-Item $zip).Length / 1MB)
Write-Host "家用版已打包：$out"
Write-Host "压缩包：$zip（$size）"
