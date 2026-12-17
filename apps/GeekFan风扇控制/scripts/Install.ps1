#Requires -RunAsAdministrator
<#
  Installs or updates GeekFan: copies dist\GeekFan to Program Files, registers the "GeekFan"
  Windows service (automatic start, restart on failure) and adds a Start menu shortcut.

  -DryRun  On a first install, start in dry-run mode: the service reads everything and computes the
           curve but never writes fan targets. Switch 风扇曲线 to 接管 on the overview page when ready.
#>
param(
    [string]$Source = (Join-Path $PSScriptRoot '..\dist\GeekFan'),
    [string]$Target = (Join-Path $env:ProgramFiles 'GeekFan'),
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'
$serviceName = 'GeekFan'
$dataRoot = Join-Path $env:ProgramData 'GeekFan'

if (-not (Test-Path (Join-Path $Source 'GeekFan.Service.exe'))) {
    throw "没有找到发布文件，请先运行 scripts\Build.ps1。"
}

$conflicts = Get-Process -ErrorAction SilentlyContinue |
    Where-Object { $_.ProcessName -like 'GeekFanController*' -or $_.ProcessName -like 'ThinkBookToolkit*' } |
    Select-Object -ExpandProperty ProcessName -Unique
if ($conflicts) {
    throw "请先彻底退出这些程序再安装：$($conflicts -join '、')。它们会和 GeekFan 同时控制风扇。"
}

$existing = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($existing -and $existing.Status -ne 'Stopped') {
    Write-Output "停止现有服务（会先交还固件控制）…"
    Stop-Service -Name $serviceName -Force
    (Get-Service -Name $serviceName).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
}
Get-Process -Name 'GeekFan' -ErrorAction SilentlyContinue | Stop-Process -Force

Write-Output "复制文件到 $Target …"
New-Item -ItemType Directory -Force $Target | Out-Null
robocopy $Source $Target /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "复制文件失败（robocopy $LASTEXITCODE）。" }

if ($DryRun -and -not (Test-Path (Join-Path $dataRoot 'config.json'))) {
    New-Item -ItemType Directory -Force $dataRoot | Out-Null
    '{ "dryRun": true }' | Set-Content -LiteralPath (Join-Path $dataRoot 'config.json') -Encoding ascii
    Write-Output "首次运行将使用演练模式（不写入风扇）。"
}

$binary = '"' + (Join-Path $Target 'GeekFan.Service.exe') + '"'
if (-not $existing) {
    New-Service -Name $serviceName -BinaryPathName $binary -DisplayName 'GeekFan 风扇控制' `
        -Description '极客模式下按自定义曲线控制 ThinkBook 16p G5 风扇；其他情况交还联想固件。' `
        -StartupType Automatic | Out-Null
} else {
    sc.exe config $serviceName binPath= $binary start= auto | Out-Null
}
sc.exe failure $serviceName reset= 86400 actions= restart/5000/restart/5000/restart/30000 | Out-Null
sc.exe failureflag $serviceName 1 | Out-Null

Write-Output "启动服务…"
Start-Service -Name $serviceName

$shell = New-Object -ComObject WScript.Shell
$shortcuts = @(
    (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\GeekFan.lnk'),
    (Join-Path ([Environment]::GetFolderPath('Desktop')) 'GeekFan.lnk')
)
foreach ($shortcut in $shortcuts) {
    $link = $shell.CreateShortcut($shortcut)
    $link.TargetPath = Join-Path $Target 'GeekFan.exe'
    $link.WorkingDirectory = $Target
    $link.Description = 'GeekFan 风扇控制'
    $link.Save()
}

# Launch the interface as the signed-in user, not elevated.
Start-Process explorer.exe (Join-Path $Target 'GeekFan.exe')
Write-Output "安装完成。服务已在后台运行，界面可从开始菜单打开。"
