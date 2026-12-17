<#
  UsbNoSuspend - 关掉 USB 省电休眠,减少"偶尔翻页/打字卡一下"
  做两件事(都可恢复):
    1. 当前电源计划(插电时): USB 选择性暂停=关, USB 集线器暂停超时=0, USB3 链路电源管理=关
    2. 所有 USB 设备(集线器/拓展坞/接收器)的"允许计算机关闭此设备以节约电源"=关
  原值保存在 C:\ProgramData\LaptopScenes\usb-backup.json, Restore 原样还原。
  用法: UsbNoSuspend.ps1 -Action Status | Apply | Restore
#>
param([ValidateSet('Status','Apply','Restore')][string]$Action = 'Status', [switch]$NoPause)
$ErrorActionPreference = 'Stop'
$Backup = Join-Path $env:ProgramData 'LaptopScenes\usb-backup.json'
$SubUsb = '2a737441-1930-4402-8d77-b2bebba308a3'
$Settings = [ordered]@{
    '选择性暂停'        = '48e6b7a6-50f5-4782-a5d4-53bb8f07e226'
    '集线器暂停超时'    = '0853a681-27c8-4100-a2fd-82013e970683'
    'USB3链路电源管理'  = 'd4e98f31-5ffe-4ce1-be31-1b38b384c009'
}
function Test-Admin { ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) }
function Pause-Exit { if (-not $NoPause -and $Action -ne 'Status') { Read-Host '按回车键关闭' | Out-Null }; exit }
if ($Action -ne 'Status' -and -not (Test-Admin)) {
    try { Start-Process powershell.exe -Verb RunAs -ArgumentList ('-NoProfile -ExecutionPolicy Bypass -File "{0}" -Action {1}' -f $PSCommandPath, $Action) -Wait } catch { Write-Host '需要管理员权限,已取消。' }
    exit
}
function Get-Plan { [regex]::Match((& powercfg.exe /getactivescheme | Out-String), '[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}').Value }
function Get-PlanVal([string]$plan, [string]$setting) {
    $o = & powercfg.exe /qh $plan $SubUsb $setting 2>$null | Out-String
    $ac = [regex]::Match($o, '交流电源设置索引:\s*(0x[0-9a-fA-F]+)'); $dc = [regex]::Match($o, '直流电源设置索引:\s*(0x[0-9a-fA-F]+)')
    if (-not $ac.Success) { $ac = [regex]::Match($o, 'AC Power Setting Index:\s*(0x[0-9a-fA-F]+)'); $dc = [regex]::Match($o, 'DC Power Setting Index:\s*(0x[0-9a-fA-F]+)') }
    @{ ac = $(if ($ac.Success) { [Convert]::ToInt32($ac.Groups[1].Value, 16) } else { $null }); dc = $(if ($dc.Success) { [Convert]::ToInt32($dc.Groups[1].Value, 16) } else { $null }) }
}
function Get-UsbPm { @(Get-WmiObject -Namespace root\wmi -Class MSPower_DeviceEnable -ErrorAction Stop | Where-Object { $_.InstanceName -match '^USB\\' }) }

switch ($Action) {
    'Status' {
        $plan = Get-Plan; Write-Host ('当前电源计划 : ' + $plan)
        foreach ($k in $Settings.Keys) { $v = Get-PlanVal $plan $Settings[$k]; Write-Host ('  {0,-14} AC={1}  DC={2}' -f $k, $v.ac, $v.dc) }
        try { $d = Get-UsbPm; Write-Host ('USB 设备省电开启数 : {0} / {1}' -f @($d | Where-Object Enable).Count, $d.Count) } catch { Write-Host 'USB 设备省电状态读取失败(需管理员权限)' }
        Write-Host ('已备份(可恢复) : ' + (Test-Path $Backup))
    }
    'Apply' {
        if (Test-Path $Backup) { Write-Host '已经应用过(存在备份)。如需重新应用请先 Restore。'; Pause-Exit }
        $plan = Get-Plan; $bk = @{ plan = $plan; settings = @{}; devices = @() }
        foreach ($k in $Settings.Keys) { $bk.settings[$Settings[$k]] = Get-PlanVal $plan $Settings[$k] }
        foreach ($k in $Settings.Keys) { & powercfg.exe /setacvalueindex $plan $SubUsb $Settings[$k] 0 | Out-Null }   # 仅插电
        & powercfg.exe /setactive $plan | Out-Null
        $n = 0
        foreach ($d in (Get-UsbPm | Where-Object Enable)) { try { $d.Enable = $false; [void]$d.Put(); $bk.devices += $d.InstanceName; $n++ } catch {} }
        New-Item -ItemType Directory -Path (Split-Path $Backup) -Force | Out-Null
        $bk | ConvertTo-Json -Depth 6 | Set-Content -Path $Backup -Encoding UTF8
        Write-Host ('完成: 电源计划 USB 省电(插电)已关;{0} 个 USB 设备已禁止省电休眠。' -f $n)
        Write-Host '建议拔插一次接收器/拓展坞或重启后再试用。要还原运行 Restore。'
        Pause-Exit
    }
    'Restore' {
        if (-not (Test-Path $Backup)) { Write-Host '没有备份,无需恢复。'; Pause-Exit }
        $bk = Get-Content $Backup -Raw -Encoding UTF8 | ConvertFrom-Json
        $plan = $bk.plan
        foreach ($p in $bk.settings.PSObject.Properties) {
            if ($null -ne $p.Value.ac) { & powercfg.exe /setacvalueindex $plan $SubUsb $p.Name ([string]$p.Value.ac) | Out-Null }
        }
        & powercfg.exe /setactive (Get-Plan) | Out-Null
        $n = 0; $names = @($bk.devices)
        foreach ($d in (Get-UsbPm)) { if ($names -contains $d.InstanceName) { try { $d.Enable = $true; [void]$d.Put(); $n++ } catch {} } }
        Remove-Item $Backup -Force
        Write-Host ('已还原: 电源计划 USB 设置,以及 {0} 个 USB 设备的省电休眠。' -f $n)
        Pause-Exit
    }
}
