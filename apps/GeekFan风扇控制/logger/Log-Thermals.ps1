#Requires -RunAsAdministrator
#Requires -Version 7.4
<#
  热表现日志采集（只读）。
  - 温度 / 功耗 / 频率：LibreHardwareMonitor（ThinkBook Toolkit 自带）+ Windows 性能计数器
  - 风扇实测转速：EC RAM 只读（0x7E 读 0x1FD0-0x1FD3，与 GeekFanController 相同，共用同一把 EC 锁）
    本脚本不包含任何 EC 写命令，也不改动模式或风扇设置。
  - -Stress：内置可复现负载，按 基线 → 满载 → 冷却 自动执行并结束；不加则一直记录到 Ctrl+C。
#>
param(
    [string]$Label = 'run',
    [switch]$Stress,
    [int]$BaselineSec = 30,
    [int]$LoadSec = 180,
    [int]$CooldownSec = 150,
    [int]$IntervalMs = 500,
    [int]$StressThreads = [Environment]::ProcessorCount,
    [switch]$NoEc
)

$ErrorActionPreference = 'Stop'
$toolkit = 'C:\Program Files\ThinkBook Toolkit'
$inpOutSha256 = '5F27ED4D5CD58A1EE23DEEB802E09E73F3A1D884CE2135F6E827F67B171269E7'
$inv = [Globalization.CultureInfo]::InvariantCulture
$logDir = Join-Path (Split-Path $PSScriptRoot -Parent) 'logs'
New-Item -ItemType Directory -Force $logDir | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$csvPath = Join-Path $logDir "$stamp-$Label.csv"
$sensorPath = Join-Path $logDir "$stamp-$Label.sensors.txt"

# ---------- 原生辅助：EC 只读 + 负载 ----------
Add-Type -TypeDefinition @'
using System;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;

public static class GfEcReader
{
    private const string Dll = @"C:\Program Files\ThinkBook Toolkit\InpOutx64.dll";
    private const short DataPort = 0x68;
    private const short CommandPort = 0x6C;
    private const byte ReadRamCommand = 0x7E;
    private static readonly TimeSpan StepTimeout = TimeSpan.FromMilliseconds(250);

    [DllImport(Dll)] private static extern short Inp32(short port);
    [DllImport(Dll)] private static extern void Out32(short port, short data);

    public static int[] ReadFanRpms()
    {
        using (var mutex = new Mutex(false, @"Global\ThinkBookToolkit.Ec68Ec6c"))
        {
            var acquired = false;
            try
            {
                try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(2)); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired)
                    throw new TimeoutException("EC mutex timeout");
                var fan1 = ReadRam(0x1FD0) | ReadRam(0x1FD1) << 8;
                var fan2 = ReadRam(0x1FD2) | ReadRam(0x1FD3) << 8;
                return new[] { fan1, fan2 };
            }
            finally
            {
                if (acquired)
                    mutex.ReleaseMutex();
            }
        }
    }

    private static byte ReadRam(ushort address)
    {
        if ((Status() & 1) != 0)
            throw new InvalidOperationException("EC output buffer busy");
        WaitInputEmpty();
        Out32(CommandPort, ReadRamCommand);
        WaitInputEmpty();
        Out32(DataPort, (short)(address >> 8));
        WaitInputEmpty();
        Out32(DataPort, (short)(address & 0xFF));
        WaitInputEmpty();
        Wait(s => (s & 1) != 0, "EC response timeout");
        return (byte)(Inp32(DataPort) & 0xFF);
    }

    private static byte Status() => (byte)(Inp32(CommandPort) & 0xFF);
    private static void WaitInputEmpty() => Wait(s => (s & 2) == 0, "EC input buffer timeout");

    private static void Wait(Func<byte, bool> condition, string error)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < StepTimeout)
        {
            if (condition(Status()))
                return;
            Thread.SpinWait(64);
        }
        throw new TimeoutException(error);
    }
}

public static class GfStress
{
    private static volatile bool _run;
    private static Thread[] _threads;
    public static double Sink;

    public static void Start(int count)
    {
        if (_run)
            return;
        _run = true;
        _threads = new Thread[count];
        for (var i = 0; i < count; i++)
        {
            _threads[i] = new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal };
            _threads[i].Start();
        }
    }

    public static void Stop()
    {
        _run = false;
        if (_threads == null)
            return;
        foreach (var thread in _threads)
            thread.Join(2000);
        _threads = null;
    }

    private static void Work()
    {
        // 8 条独立的 SIMD 乘加链，固定点为 1.0，数值始终保持正常范围。
        var a = new Vector<double>(0.999999);
        var b = new Vector<double>(0.000001);
        Vector<double> x0 = new Vector<double>(1.1), x1 = new Vector<double>(1.2),
                       x2 = new Vector<double>(1.3), x3 = new Vector<double>(1.4),
                       x4 = new Vector<double>(0.9), x5 = new Vector<double>(0.8),
                       x6 = new Vector<double>(0.7), x7 = new Vector<double>(0.6);
        while (_run)
        {
            for (var i = 0; i < 200000; i++)
            {
                x0 = x0 * a + b; x1 = x1 * a + b; x2 = x2 * a + b; x3 = x3 * a + b;
                x4 = x4 * a + b; x5 = x5 * a + b; x6 = x6 * a + b; x7 = x7 * a + b;
            }
        }
        Sink += x0[0] + x1[0] + x2[0] + x3[0] + x4[0] + x5[0] + x6[0] + x7[0];
    }
}
'@

# ---------- 传感器 ----------
Add-Type -Path (Join-Path $toolkit 'LibreHardwareMonitorLib.dll')
$computer = [LibreHardwareMonitor.Hardware.Computer]::new()
$computer.IsCpuEnabled = $true
$computer.IsGpuEnabled = $true
$computer.Open()

function Update-Hardware {
    foreach ($hardware in $computer.Hardware) {
        $hardware.Update()
        foreach ($sub in $hardware.SubHardware) { $sub.Update() }
    }
}

function Get-AllSensors {
    foreach ($hardware in $computer.Hardware) {
        foreach ($sensor in $hardware.Sensors) { $sensor }
        foreach ($sub in $hardware.SubHardware) { foreach ($sensor in $sub.Sensors) { $sensor } }
    }
}

function Find-Sensor($sensors, [string]$type, [string[]]$names) {
    foreach ($name in $names) {
        $match = $sensors | Where-Object { "$($_.SensorType)" -eq $type -and $_.Name -eq $name } | Select-Object -First 1
        if ($match) { return $match }
    }
    return $null
}

Update-Hardware
Start-Sleep -Milliseconds 300
Update-Hardware
$all = @(Get-AllSensors)
$cpuSensors = @($all | Where-Object { "$($_.Hardware.HardwareType)" -eq 'Cpu' })
$gpuSensors = @($all | Where-Object { "$($_.Hardware.HardwareType)" -eq 'GpuNvidia' })

$sCpuPkg = Find-Sensor $cpuSensors 'Temperature' @('CPU Package', 'Core Max')
$sCpuMax = Find-Sensor $cpuSensors 'Temperature' @('Core Max', 'CPU Package')
$sCpuPow = Find-Sensor $cpuSensors 'Power' @('CPU Package')
$sCpuClocks = @($cpuSensors | Where-Object { "$($_.SensorType)" -eq 'Clock' -and $_.Name -match 'Core' })
$sGpuTemp = Find-Sensor $gpuSensors 'Temperature' @('GPU Core', 'GPU Hot Spot')
$sGpuPow = Find-Sensor $gpuSensors 'Power' @('GPU Package', 'GPU Power', 'GPU Core')
$sGpuClock = Find-Sensor $gpuSensors 'Clock' @('GPU Core')
$sGpuLoad = Find-Sensor $gpuSensors 'Load' @('GPU Core')

$all | Sort-Object { "$($_.Hardware.Name)" }, { "$($_.SensorType)" }, Name |
    ForEach-Object { "{0} | {1} | {2} | {3}" -f $_.Hardware.Name, $_.SensorType, $_.Name, $_.Value } |
    Set-Content -LiteralPath $sensorPath -Encoding utf8

function Show-Pick($title, $sensor) { Write-Host ("  {0,-12} {1}" -f $title, $(if ($sensor) { "$($sensor.Hardware.Name) / $($sensor.Name)" } else { '未找到' })) }
Write-Host "传感器选择："
Show-Pick 'CPU 温度' $sCpuPkg
Show-Pick 'CPU 核心最高' $sCpuMax
Show-Pick 'CPU 功耗' $sCpuPow
Write-Host ("  {0,-12} {1} 个核心频率" -f 'CPU 频率', $sCpuClocks.Count)
Show-Pick 'GPU 温度' $sGpuTemp
Show-Pick 'GPU 功耗' $sGpuPow

# ---------- 性能计数器 ----------
function New-Counter($category, $counter, $instance) {
    try { $c = [Diagnostics.PerformanceCounter]::new($category, $counter, $instance, $true); $null = $c.NextValue(); return $c }
    catch { Write-Host "计数器不可用：$category\$counter"; return $null }
}
$cRapl = New-Counter 'Energy Meter' 'Power' 'RAPL_Package0_PKG'
$cFreq = New-Counter 'Processor Information' 'Actual Frequency' '_Total'
$cUtil = New-Counter 'Processor Information' '% Processor Utility' '_Total'
$cFlags = New-Counter 'Processor Information' 'Performance Limit Flags' '_Total'
$cLimit = New-Counter 'Processor Information' '% Performance Limit' '_Total'

# ---------- EC 只读 ----------
$ecEnabled = -not $NoEc
if ($ecEnabled) {
    $hash = (Get-FileHash (Join-Path $toolkit 'InpOutx64.dll') -Algorithm SHA256).Hash
    if ($hash -ne $inpOutSha256) {
        Write-Host "InpOutx64.dll 哈希不符，已关闭风扇转速读取。" -ForegroundColor Yellow
        $ecEnabled = $false
    }
}

$modeKey = 'HKLM:\SYSTEM\CurrentControlSet\Services\LenovoProcessManagement\Performance\PowerSlider'
$modeNames = @{ 0 = 'Intelligent'; 1 = 'PowerSaving'; 3 = 'Performance'; 4 = 'Geek' }
function Get-LenovoMode {
    try {
        $k = Get-ItemProperty $modeKey
        $v = if (($k.ITS_FN_Capability -band 0x10) -ne 0) { $k.ITS_CurrentSettingV } else { $k.ITS_CurrentSetting }
        return $modeNames[[int]$v] ?? "Unknown($v)"
    }
    catch { return 'Unknown' }
}

function F($value, [string]$format = '0.0') {
    if ($null -eq $value) { return '' }
    return ([double]$value).ToString($format, $inv)
}
function Read-Counter($counter) { if ($counter) { try { return $counter.NextValue() } catch { } } return $null }

# ---------- 主循环 ----------
$writer = [IO.StreamWriter]::new($csvPath, $false, [Text.UTF8Encoding]::new($false))
$writer.WriteLine('t_s,clock,phase,mode,cpu_pkg_c,cpu_coremax_c,cpu_pkg_w,rapl_pkg_w,freq_mhz,core_clk_avg_mhz,core_clk_max_mhz,util_pct,perf_limit_flags,perf_limit_pct,gpu_c,gpu_w,gpu_clk_mhz,gpu_load_pct,fan1_rpm,fan2_rpm')

$phaseEnds = @(if ($Stress) {
    @{ Name = 'baseline'; End = $BaselineSec }
    @{ Name = 'load'; End = $BaselineSec + $LoadSec }
    @{ Name = 'cooldown'; End = $BaselineSec + $LoadSec + $CooldownSec }
} else {
    @{ Name = 'manual'; End = [double]::MaxValue }
})
$fan1 = $null; $fan2 = $null; $ecErrors = 0; $lastEc = -10.0; $lastPrint = -10.0
$phaseIndex = 0
$clock = [Diagnostics.Stopwatch]::StartNew()

Write-Host ""
Write-Host "记录中 → $csvPath" -ForegroundColor Green
Write-Host $(if ($Stress) { "负载流程：基线 $BaselineSec s → 满载 $LoadSec s（$StressThreads 线程）→ 冷却 $CooldownSec s，结束后自动停止。随时可按 Ctrl+C。" } else { "手动模式：开始你的负载，结束后按 Ctrl+C。" })

try {
    while ($true) {
        $tickStart = $clock.Elapsed.TotalSeconds
        while ($tickStart -ge $phaseEnds[$phaseIndex].End) {
            $phaseIndex++
            if ($phaseIndex -ge $phaseEnds.Count) { break }
        }
        if ($phaseIndex -ge $phaseEnds.Count) { break }
        $phase = $phaseEnds[$phaseIndex].Name
        if ($Stress -and $phase -eq 'load') { [GfStress]::Start($StressThreads) }
        elseif ($Stress) { [GfStress]::Stop() }

        Update-Hardware
        $clocks = @($sCpuClocks | ForEach-Object { $_.Value } | Where-Object { $null -ne $_ -and $_ -gt 0 })
        $clkAvg = if ($clocks.Count) { ($clocks | Measure-Object -Average).Average } else { $null }
        $clkMax = if ($clocks.Count) { ($clocks | Measure-Object -Maximum).Maximum } else { $null }

        if ($ecEnabled -and ($tickStart - $lastEc) -ge 1.0) {
            $lastEc = $tickStart
            try { $rpm = [GfEcReader]::ReadFanRpms(); $fan1 = $rpm[0]; $fan2 = $rpm[1]; $ecErrors = 0 }
            catch {
                $ecErrors++; $fan1 = $null; $fan2 = $null
                if ($ecErrors -ge 5) { $ecEnabled = $false; Write-Host "风扇转速连续读取失败，已停止读取：$($_.Exception.Message)" -ForegroundColor Yellow }
            }
        }

        $rapl = Read-Counter $cRapl
        $values = @(
            (F $tickStart '0.00'), (Get-Date -Format 'HH:mm:ss.fff'), $phase, (Get-LenovoMode),
            (F $sCpuPkg.Value), (F $sCpuMax.Value), (F $sCpuPow.Value), (F $(if ($null -ne $rapl) { $rapl / 1000 })),
            (F (Read-Counter $cFreq) '0'), (F $clkAvg '0'), (F $clkMax '0'), (F (Read-Counter $cUtil)),
            (F (Read-Counter $cFlags) '0'), (F (Read-Counter $cLimit) '0'),
            (F $sGpuTemp.Value), (F $sGpuPow.Value), (F $sGpuClock.Value '0'), (F $sGpuLoad.Value '0'),
            (F $fan1 '0'), (F $fan2 '0')
        )
        $writer.WriteLine($values -join ',')
        $writer.Flush()

        if (($tickStart - $lastPrint) -ge 2.0) {
            $lastPrint = $tickStart
            Write-Host ("{0,6:0}s {1,-9} CPU {2,5}°C {3,6}W {4,5}MHz | GPU {5,5}°C {6,6}W | 风扇 {7,5} / {8,5} RPM" -f
                $tickStart, $phase, (F $sCpuPkg.Value), (F $sCpuPow.Value), (F $clkAvg '0'),
                (F $sGpuTemp.Value), (F $sGpuPow.Value), (F $fan1 '0'), (F $fan2 '0'))
        }

        $sleep = $IntervalMs - [int](($clock.Elapsed.TotalSeconds - $tickStart) * 1000)
        if ($sleep -gt 0) { Start-Sleep -Milliseconds $sleep }
    }
}
finally {
    [GfStress]::Stop()
    $writer.Dispose()
    try { $computer.Close() } catch { }
    Write-Host ""
    Write-Host "已结束。日志：$csvPath" -ForegroundColor Green
}
