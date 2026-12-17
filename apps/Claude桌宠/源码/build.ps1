# 重新编译 Claude 桌宠，并把新版放到应用文件夹（这个脚本所在的"源码"文件夹的上一层）。
# 用法：在 PowerShell 里运行  .\build.ps1          （编译、替换、重新启动）
#                        .\build.ps1 -NoStart （只编译替换，不启动）
param([switch]$NoStart)
$ErrorActionPreference = 'Stop'

$src  = $PSScriptRoot
$app  = Split-Path $src -Parent
$proj = Join-Path $src 'src\ClaudePet\ClaudePet.csproj'
$tmp  = Join-Path $env:TEMP 'ClaudePet-publish'

if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
dotnet publish $proj -c Release -o $tmp -nologo
if ($LASTEXITCODE -ne 0) { throw "编译失败" }

# 先退出正在运行的桌宠，否则 exe 被占用替换不了
Get-Process ClaudePet -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

Copy-Item (Join-Path $tmp 'ClaudePet.exe') $app -Force
$ui = Join-Path $app 'ui'
if (Test-Path $ui) { Remove-Item $ui -Recurse -Force }
Copy-Item (Join-Path $tmp 'ui') $ui -Recurse
Remove-Item $tmp -Recurse -Force

# 开始菜单快捷方式（没有就补上，位置变了就更新）
$lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Claude桌宠.lnk'
$ws = New-Object -ComObject WScript.Shell
$s = $ws.CreateShortcut($lnk)
$s.TargetPath = Join-Path $app 'ClaudePet.exe'
$s.WorkingDirectory = $app
$s.IconLocation = (Join-Path $app 'ClaudePet.exe') + ',0'
$s.Description = 'Claude 桌宠：键盘上跳舞打字的像素小螃蟹'
$s.Save()

Write-Host "已更新：$app"
if (-not $NoStart) { Start-Process (Join-Path $app 'ClaudePet.exe') -WorkingDirectory $app }
