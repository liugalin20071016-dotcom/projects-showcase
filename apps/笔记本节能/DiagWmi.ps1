# 只读诊断: 为什么联想固件功耗接口 (LENOVO_OTHER_METHOD) 读取失败。不写任何东西。
# 结果同时保存到本脚本所在目录的 诊断结果.txt
param([switch]$NoPause)
$ErrorActionPreference = 'Continue'
$out = Join-Path $PSScriptRoot '诊断结果.txt'
if (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Start-Process powershell.exe -Verb RunAs -ArgumentList ('-NoProfile -ExecutionPolicy Bypass -File "{0}"' -f $PSCommandPath) -Wait; exit
}
$lines = New-Object System.Collections.Generic.List[string]
function L([string]$s) { $lines.Add($s); Write-Host $s }
function Try-It([string]$title, [scriptblock]$b) {
    try { $r = & $b; L ("[OK ] $title -> $r") }
    catch { L ("[ERR] $title -> {0}: {1}" -f $_.Exception.GetType().Name, ($_.Exception.Message -replace '\s+', ' ')) }
}
L ('时间 ' + (Get-Date -Format s) + '  PS ' + $PSVersionTable.PSVersion + '  型号 ' + (Get-CimInstance Win32_ComputerSystemProduct).Version + '  BIOS ' + (Get-CimInstance Win32_BIOS).SMBIOSBIOSVersion)
L '--- root\wmi 下的 LENOVO_* 类'
Try-It '列出类' { (Get-CimClass -Namespace root\wmi -ClassName 'LENOVO_*' -ErrorAction Stop | Select-Object -ExpandProperty CimClassName | Sort-Object) -join ', ' }
L '--- LENOVO_OTHER_METHOD 的方法定义'
try {
    $c = Get-CimClass -Namespace root\wmi -ClassName LENOVO_OTHER_METHOD -ErrorAction Stop
    foreach ($m in $c.CimClassMethods) {
        L ('方法 ' + $m.Name + ' : ' + (($m.Parameters | ForEach-Object { '{0} {1} [{2}]' -f $_.CimType, $_.Name, (($_.Qualifiers | Where-Object { $_.Name -in 'in','out' } | ForEach-Object Name) -join '/') }) -join ' ; '))
    }
} catch { L ('读类定义失败: ' + $_.Exception.Message) }
L '--- 实例'
Try-It '实例列表' { (Get-CimInstance -Namespace root\wmi -ClassName LENOVO_OTHER_METHOD -ErrorAction Stop | ForEach-Object { 'InstanceName=' + $_.InstanceName + ' Active=' + $_.Active }) -join ' | ' }
$id = [uint32]0x01020000   # CpuPl1, 只读
L '--- 读取 GetFeatureValue(0x01020000) 的几种调用方式'
Try-It 'A. Invoke-CimMethod IDs' {
    $o = Get-CimInstance -Namespace root\wmi -ClassName LENOVO_OTHER_METHOD -ErrorAction Stop | Select-Object -First 1
    $r = Invoke-CimMethod -InputObject $o -MethodName GetFeatureValue -Arguments @{ IDs = $id } -ErrorAction Stop
    ($r | Out-String).Trim() -replace '\s+', ' '
}
Try-It 'B. Invoke-CimMethod 用 -Query 方式' {
    $r = Invoke-CimMethod -Namespace root\wmi -Query 'SELECT * FROM LENOVO_OTHER_METHOD' -MethodName GetFeatureValue -Arguments @{ IDs = $id } -ErrorAction Stop
    ($r | Out-String).Trim() -replace '\s+', ' '
}
Try-It 'C. Invoke-WmiMethod (旧接口)' {
    $o = Get-WmiObject -Namespace root\wmi -Class LENOVO_OTHER_METHOD -ErrorAction Stop | Select-Object -First 1
    $r = $o.GetFeatureValue($id)
    ($r | Out-String).Trim() -replace '\s+', ' '
}
Try-It 'D. .NET ManagementObject 位置参数 [id, out value] (Toolkit 第一种)' {
    $o = Get-WmiObject -Namespace root\wmi -Class LENOVO_OTHER_METHOD -ErrorAction Stop | Select-Object -First 1
    $a = [object[]]@($id, $null)
    $mi = [System.Management.ManagementObject].GetMethod('InvokeMethod', [type[]]@([string], [object[]]))
    $null = $mi.Invoke($o, @('GetFeatureValue', $a))
    'out=' + $a[1]
}
Try-It 'E. .NET ManagementObject 位置参数 [id] (Toolkit 第二种)' {
    $o = Get-WmiObject -Namespace root\wmi -Class LENOVO_OTHER_METHOD -ErrorAction Stop | Select-Object -First 1
    $a = [object[]]@($id)
    $mi = [System.Management.ManagementObject].GetMethod('InvokeMethod', [type[]]@([string], [object[]]))
    'ret=' + $mi.Invoke($o, @('GetFeatureValue', $a))
}
Try-It 'F. 读 IDs 的相邻值 0x01010000 (CpuPl2)' {
    $o = Get-CimInstance -Namespace root\wmi -ClassName LENOVO_OTHER_METHOD -ErrorAction Stop | Select-Object -First 1
    ((Invoke-CimMethod -InputObject $o -MethodName GetFeatureValue -Arguments @{ IDs = [uint32]0x01010000 } -ErrorAction Stop) | Out-String).Trim() -replace '\s+', ' '
}
L '--- 相关服务/驱动'
Try-It '服务' { (Get-CimInstance Win32_Service | Where-Object { $_.Name -match 'LenovoProcessManagement|LITSSVC|LenovoVantage|LenovoPcManager|LenovoFn' } | ForEach-Object { $_.Name + '=' + $_.State }) -join ', ' }
L '--- BIOS 辅助类 (Toolkit 里另一路)'
Try-It 'LENOVO_BIOS_ASSISTANT 实例数' { @(Get-CimInstance -Namespace root\wmi -ClassName LENOVO_BIOS_ASSISTANT -ErrorAction Stop).Count }
$lines | Set-Content -Path $out -Encoding UTF8
Write-Host ''; Write-Host ('结果已保存: ' + $out)
if (-not $NoPause) { Read-Host '按回车键关闭' | Out-Null }
