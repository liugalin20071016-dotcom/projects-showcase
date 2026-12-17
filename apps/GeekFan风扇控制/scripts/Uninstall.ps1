#Requires -RunAsAdministrator
<#
  Removes the GeekFan service, program files and shortcut. Fans go back to Lenovo firmware control.
  -RemoveData also deletes %ProgramData%\GeekFan (config and logs).
#>
param(
    [string]$Target = (Join-Path $env:ProgramFiles 'GeekFan'),
    [switch]$RemoveData
)

$ErrorActionPreference = 'Stop'
$serviceName = 'GeekFan'

Get-Process -Name 'GeekFan' -ErrorAction SilentlyContinue | Stop-Process -Force
$service = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
if ($service) {
    if ($service.Status -ne 'Stopped') {
        Stop-Service -Name $serviceName -Force
        (Get-Service -Name $serviceName).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(30))
    }
    sc.exe delete $serviceName | Out-Null
}

$exe = Join-Path $Target 'GeekFan.Service.exe'
if (Test-Path $exe) {
    # Belt and braces: the service already restores on stop.
    & $exe --restore
}

Remove-Item (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\GeekFan.lnk') -ErrorAction SilentlyContinue
Remove-Item (Join-Path ([Environment]::GetFolderPath('Desktop')) 'GeekFan.lnk') -ErrorAction SilentlyContinue
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'GeekFan' -ErrorAction SilentlyContinue
if (Test-Path $Target) { Remove-Item $Target -Recurse -Force }
if ($RemoveData) { Remove-Item (Join-Path $env:ProgramData 'GeekFan') -Recurse -Force -ErrorAction SilentlyContinue }
Write-Output "已卸载。风扇由联想固件控制。"
