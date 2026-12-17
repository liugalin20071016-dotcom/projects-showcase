# 电脑体检（只读，不修改任何设置）
# 用法：右键 → 使用 PowerShell 运行；或在 PowerShell 里：
#   powershell -ExecutionPolicy Bypass -File .\电脑体检.ps1
# 结果会保存到桌面「电脑体检_日期时间.txt」
$ErrorActionPreference = 'SilentlyContinue'
$out = New-Object System.Collections.Generic.List[string]
function W([string]$s) { $out.Add($s); Write-Host $s }
function T($obj) { ($obj | Format-Table -AutoSize | Out-String -Width 200).TrimEnd() -split "`r?`n" | ForEach-Object { W $_ } }
function H([string]$s) { W ''; W ('==== ' + $s + ' ====') }
$cores = [Environment]::ProcessorCount

W ('电脑体检报告  ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'))

# ---------- 系统 ----------
H '系统'
$os = Get-CimInstance Win32_OperatingSystem
$cs = Get-CimInstance Win32_ComputerSystem
$up = (Get-Date) - $os.LastBootUpTime
W ('系统：' + $os.Caption + '  版本 ' + $os.Version + '  ' + $os.OSArchitecture)
W ('机器：' + $cs.Manufacturer + ' ' + $cs.Model)
W ('已开机：{0} 天 {1} 小时 {2} 分' -f $up.Days, $up.Hours, $up.Minutes)
$plan = (powercfg /getactivescheme) -join ' '
W ('电源计划：' + $plan)

# ---------- CPU ----------
H 'CPU'
Get-CimInstance Win32_Processor | ForEach-Object {
    W ('型号：' + $_.Name.Trim())
    W ('核心：{0} 核 / {1} 线程   最高频率 {2} MHz   当前频率 {3} MHz' -f $_.NumberOfCores, $_.NumberOfLogicalProcessors, $_.MaxClockSpeed, $_.CurrentClockSpeed)
}
$load = @()
for ($i = 0; $i -lt 3; $i++) {
    $v = (Get-CimInstance Win32_PerfFormattedData_PerfOS_Processor -Filter "Name='_Total'").PercentProcessorTime
    if ($null -eq $v) { $v = [math]::Round((Get-CimInstance Win32_Processor | Measure-Object LoadPercentage -Average).Average) }
    $load += $v
    Start-Sleep -Milliseconds 700
}
W ('当前整体 CPU 占用（3 次采样）：' + ($load -join '% / ') + '%')

# ---------- 内存 ----------
H '内存'
$totalGB = [math]::Round($os.TotalVisibleMemorySize / 1MB, 1)
$freeGB = [math]::Round($os.FreePhysicalMemory / 1MB, 1)
W ('物理内存：共 {0} GB，可用 {1} GB，已用 {2}%' -f $totalGB, $freeGB, [math]::Round(100 - $os.FreePhysicalMemory * 100 / $os.TotalVisibleMemorySize))
$commitTot = [math]::Round($os.TotalVirtualMemorySize / 1MB, 1)
$commitFree = [math]::Round($os.FreeVirtualMemory / 1MB, 1)
W ('提交内存（含虚拟内存）：共 {0} GB，剩余 {1} GB' -f $commitTot, $commitFree)
Get-CimInstance Win32_PageFileUsage | ForEach-Object { W ('虚拟内存文件：{0}  大小 {1} MB  当前用了 {2} MB  峰值 {3} MB' -f $_.Name, $_.AllocatedBaseSize, $_.CurrentUsage, $_.PeakUsage) }
$mem = Get-CimInstance Win32_PhysicalMemory
if ($mem) { W ('内存条：' + (($mem | ForEach-Object { '{0} GB {1}MHz' -f ($_.Capacity / 1GB), $_.Speed }) -join '，')) }

# ---------- 硬盘 ----------
H '硬盘'
$pd = Get-PhysicalDisk
if ($pd) {
    T ($pd | Select-Object @{n='硬盘';e={$_.FriendlyName}}, @{n='类型';e={ if ($_.MediaType -eq 'SSD') {'固态 SSD'} elseif ($_.MediaType -eq 'HDD') {'机械 HDD'} else {'' + $_.MediaType} }}, @{n='接口';e={$_.BusType}}, @{n='容量GB';e={[math]::Round($_.Size / 1GB)}}, @{n='健康';e={$_.HealthStatus}})
} else {
    T (Get-CimInstance Win32_DiskDrive | Select-Object Model, @{n='容量GB';e={[math]::Round($_.Size / 1GB)}}, InterfaceType)
}
T (Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' | Select-Object @{n='分区';e={$_.DeviceID}}, @{n='总GB';e={[math]::Round($_.Size / 1GB, 1)}}, @{n='剩余GB';e={[math]::Round($_.FreeSpace / 1GB, 1)}}, @{n='剩余%';e={[math]::Round($_.FreeSpace * 100 / $_.Size)}})
$dk = Get-CimInstance Win32_PerfFormattedData_PerfDisk_PhysicalDisk -Filter "Name='_Total'"
if ($dk) { W ('硬盘繁忙度：{0}%   排队请求 {1}   读 {2} KB/s   写 {3} KB/s' -f $dk.PercentDiskTime, $dk.CurrentDiskQueueLength, [math]::Round($dk.DiskReadBytesPersec / 1KB), [math]::Round($dk.DiskWriteBytesPersec / 1KB)) }

# ---------- 显卡 ----------
H '显卡'
Get-CimInstance Win32_VideoController | ForEach-Object {
    $d = ''
    if ($_.DriverDate) { $d = $_.DriverDate.ToString('yyyy-MM-dd') }
    W ('{0}   驱动 {1}（{2}）  分辨率 {3}x{4}' -f $_.Name, $_.DriverVersion, $d, $_.CurrentHorizontalResolution, $_.CurrentVerticalResolution)
}

# ---------- 最占资源的程序（采样 5 秒） ----------
H '最占 CPU 的程序（采样 5 秒，按程序合计，整机百分比）'
$s1 = @{}
Get-Process | ForEach-Object { $s1[$_.Id] = $_.TotalProcessorTime.TotalSeconds }
$t0 = Get-Date
Start-Sleep 5
$el = ((Get-Date) - $t0).TotalSeconds
$rows = Get-Process | Where-Object { $s1.ContainsKey($_.Id) } | ForEach-Object {
    [pscustomobject]@{ Name = $_.ProcessName; Cpu = ($_.TotalProcessorTime.TotalSeconds - $s1[$_.Id]); Mem = $_.WorkingSet64 }
}
$byName = $rows | Group-Object Name | ForEach-Object {
    [pscustomobject]@{
        '程序' = $_.Name
        '进程数' = $_.Count
        'CPU%' = [math]::Round(($_.Group | Measure-Object Cpu -Sum).Sum / $el / $cores * 100, 1)
        '内存MB' = [math]::Round(($_.Group | Measure-Object Mem -Sum).Sum / 1MB)
    }
}
T ($byName | Sort-Object 'CPU%' -Descending | Select-Object -First 12)

H '最占内存的程序（按程序合计）'
T ($byName | Sort-Object '内存MB' -Descending | Select-Object -First 12)

# ---------- WebView2 ----------
H 'WebView2（网页内核）是谁在用'
$wv = Get-CimInstance Win32_Process -Filter "Name='msedgewebview2.exe'"
if ($wv) {
    T ($wv | ForEach-Object {
        $h = '?'
        if ($_.CommandLine -match '--webview-exe-name=(\S+)') { $h = $matches[1] }
        $type = 'browser'
        if ($_.CommandLine -match '--type=(\S+)') { $type = $matches[1] }
        $id = [int]$_.ProcessId
        $c = 0
        $p = Get-Process -Id $id
        if ($p -and $s1.ContainsKey($id)) { $c = [math]::Round(($p.TotalProcessorTime.TotalSeconds - $s1[$id]) / $el / $cores * 100, 1) }
        [pscustomobject]@{ '程序' = $h; '类型' = $type; 'CPU%' = $c; '内存MB' = [math]::Round($_.WorkingSetSize / 1MB) }
    } | Sort-Object 'CPU%' -Descending)
    $gpu = $wv | Where-Object { $_.CommandLine -match '--type=gpu-process' }
    foreach ($g in $gpu) {
        $h = '?'
        if ($g.CommandLine -match '--webview-exe-name=(\S+)') { $h = $matches[1] }
        $flags = ([regex]::Matches($g.CommandLine, '--(use-gl|use-angle|disable-gpu[\w-]*|swiftshader[\w-]*)=?\S*') | ForEach-Object { $_.Value }) -join ' '
        $soft = ($g.CommandLine -match 'swiftshader') -or ($g.CommandLine -match '--disable-gpu')
        W ('{0} 的显卡进程：{1}   {2}' -f $h, $(if ($soft) { '⚠ 用 CPU 软件渲染（没用上显卡）' } else { '没发现软件渲染标记（粗判）' }), $flags)
    }
} else { W '没有 WebView2 进程在运行' }

# ---------- 开机自启 ----------
H '开机自启项'
T (Get-CimInstance Win32_StartupCommand | Select-Object @{n='名称';e={$_.Name}}, @{n='位置';e={ $_.Location -replace '^HKU\\S-[\d-]+\\', 'HKCU\' -replace '\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run$', '\Run' }}, @{n='命令';e={ if ($_.Command.Length -gt 90) { $_.Command.Substring(0, 90) + '…' } else { $_.Command } }})

# ---------- 其它 ----------
H '其它'
$net4 = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full').Release
$net35 = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v3.5').Install
W ('.NET 4 版本号：{0}   .NET 3.5 已装：{1}' -f $net4, $(if ($net35 -eq 1) { '是' } else { '否' }))
$wu = Get-Service wuauserv
W ('Windows 更新服务：' + $wu.Status)

$file = Join-Path ([Environment]::GetFolderPath('Desktop')) ('电脑体检_' + (Get-Date -Format 'yyyyMMdd_HHmm') + '.txt')
$out | Out-File -FilePath $file -Encoding utf8
Write-Host ''
Write-Host ('报告已保存到：' + $file) -ForegroundColor Green
if ($Host.Name -eq 'ConsoleHost') { Read-Host '按回车关闭' | Out-Null }
