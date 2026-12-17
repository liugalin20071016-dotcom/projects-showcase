#Requires -RunAsAdministrator
<#
  联想 WMI 风扇接口只读探测。
  只做两类操作：查询 WMI 数据类；调用白名单里的 Get*/Is* 读取方法。
  不调用任何 Set*/Notify* 方法，不访问 EC 端口，不改动任何设置。
  结果写入同目录 probe-result-<当前模式>.txt。
#>
$ErrorActionPreference = 'Continue'
$ns = 'root\WMI'
$lines = [System.Collections.Generic.List[string]]::new()

function W([string]$text) { $lines.Add($text); Write-Host $text }

function Format-Value($value) {
    if ($null -eq $value) { return '<null>' }
    if ($value -is [array]) { return '[' + (($value | ForEach-Object { "$_" }) -join ' ') + ']' }
    return "$value"
}

function Assert-ReadOnly([string]$method) {
    if ($method -match '^(Set|Notify)' -or $method -notmatch '^(Get|Is|Fan_Get_)') {
        throw "拒绝调用非只读方法：$method"
    }
}

function Invoke-ReadMethod($instance, [string]$method, [hashtable]$arguments = @{}) {
    Assert-ReadOnly $method
    try {
        $result = Invoke-CimMethod -InputObject $instance -MethodName $method -Arguments $arguments -ErrorAction Stop
        $pairs = $result.CimInstanceProperties |
            Where-Object Name -ne 'ReturnValue' |
            ForEach-Object { "$($_.Name)=$(Format-Value $_.Value)" }
        return ($pairs -join ' | ')
    }
    catch {
        return "ERR: $($_.Exception.Message)"
    }
}

function Dump-DataClass([string]$className, [int]$maxInstances = 80) {
    W ""
    W "===== $className"
    try {
        $instances = @(Get-CimInstance -Namespace $ns -ClassName $className -ErrorAction Stop)
        W "instances=$($instances.Count)"
        foreach ($instance in ($instances | Select-Object -First $maxInstances)) {
            $pairs = $instance.CimInstanceProperties |
                Where-Object { $_.Name -notin 'InstanceName', 'Active' } |
                ForEach-Object { "$($_.Name)=$(Format-Value $_.Value)" }
            W ("  " + ($pairs -join ' | '))
        }
        return $instances
    }
    catch {
        W "ERR: $($_.Exception.Message)"
        return @()
    }
}

# ---------- 0. 环境 ----------
W "# Lenovo fan WMI probe  $(Get-Date -Format o)"
$bios = Get-ItemProperty 'HKLM:\HARDWARE\DESCRIPTION\System\BIOS'
W "device: $($bios.SystemManufacturer) $($bios.SystemProductName) / $($bios.SystemFamily) / BIOS $($bios.BIOSVersion) ($($bios.BIOSReleaseDate))"
$slider = Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Services\LenovoProcessManagement\Performance\PowerSlider' -ErrorAction SilentlyContinue
$modeNames = @{ 0 = 'Intelligent'; 1 = 'PowerSaving'; 3 = 'Performance'; 4 = 'Geek' }
$modeValue = if (($slider.ITS_FN_Capability -band 0x10) -ne 0) { $slider.ITS_CurrentSettingV } else { $slider.ITS_CurrentSetting }
W "lenovo mode: $modeValue ($($modeNames[[int]$modeValue]))  dispatcher version: $($slider.Version)"
$running = Get-Process -Name 'GeekFanController', 'ThinkBookToolkit*' -ErrorAction SilentlyContinue | Select-Object -ExpandProperty ProcessName -Unique
W "fan tools running: $(if ($running) { $running -join ', ' } else { 'none' })"
W "ac power: $((Get-CimInstance -Namespace root\WMI -ClassName BatteryStatus -ErrorAction SilentlyContinue | Select-Object -First 1).PowerOnline)"

# ---------- 1. 风扇数据类 ----------
$fanTables = Dump-DataClass 'LENOVO_FAN_TABLE_DATA'
Dump-DataClass 'LENOVO_FAN_MAX_SPEED_DATA' | Out-Null
Dump-DataClass 'LENOVO_FAN_TEST_DATA' | Out-Null

# ---------- 2. GameZone 读取方法 ----------
W ""
W "===== LENOVO_GAMEZONE_DATA (getters)"
$gameZone = Get-CimInstance -Namespace $ns -ClassName LENOVO_GAMEZONE_DATA -ErrorAction SilentlyContinue | Select-Object -First 1
if ($null -eq $gameZone) {
    W "ERR: 无法获取 LENOVO_GAMEZONE_DATA 实例"
}
else {
    $getters = @(
        'GetVersion', 'GetProductInfo', 'GetHardwareInfoSupportVersion',
        'GetThermalMode', 'GetThermalTableID', 'IsSupportSmartFan', 'GetSmartFanMode', 'GetSmartFanSetting',
        'GetFanCount', 'GetFanMaxSpeed', 'GetFan1Speed', 'GetFan2Speed',
        'IsSupportFanCooling', 'GetFanCoolingStatus',
        'GetCPUTemp', 'GetGPUTemp', 'GetIRTemp', 'GetTriggerTemperatureValue',
        'GetCpuFrequency', 'GetGPUPow', 'GetGPUOCPow', 'GetGPUOCType',
        'IsSupportCpuOC', 'IsSupportGpuOC', 'IsBIOSSupportOC', 'GetBIOSOCMode', 'IsACFitForOC',
        'GetIntelligentSubMode', 'GetPowerChargeMode'
    )
    foreach ($method in $getters) {
        W ("  {0,-30} {1}" -f $method, (Invoke-ReadMethod $gameZone $method))
    }

    W ""
    W "  -- 连续 5 次读取转速与温度（间隔 1 s）"
    for ($i = 1; $i -le 5; $i++) {
        $fan1 = Invoke-ReadMethod $gameZone 'GetFan1Speed'
        $fan2 = Invoke-ReadMethod $gameZone 'GetFan2Speed'
        $cpu = Invoke-ReadMethod $gameZone 'GetCPUTemp'
        $gpu = Invoke-ReadMethod $gameZone 'GetGPUTemp'
        W "  #$i  fan1 $fan1 ; fan2 $fan2 ; cpu $cpu ; gpu $gpu"
        Start-Sleep -Seconds 1
    }
}

# ---------- 3. 风扇表读取 ----------
W ""
W "===== LENOVO_FAN_METHOD.Fan_Get_Table"
$fanMethod = Get-CimInstance -Namespace $ns -ClassName LENOVO_FAN_METHOD -ErrorAction SilentlyContinue | Select-Object -First 1
if ($null -eq $fanMethod) {
    W "ERR: 无法获取 LENOVO_FAN_METHOD 实例"
}
else {
    $pairs = @($fanTables | Where-Object { $null -ne $_.Fan_Id } |
        ForEach-Object { , @([byte]$_.Fan_Id, [byte]$_.Sensor_ID) })
    if ($pairs.Count -eq 0) {
        W "  （数据类不可读，改为遍历 FanID 0-2 × SensorID 0-4）"
        $pairs = foreach ($fan in 0..2) { foreach ($sensor in 0..4) { , @([byte]$fan, [byte]$sensor) } }
    }
    foreach ($pair in $pairs) {
        $result = Invoke-ReadMethod $fanMethod 'Fan_Get_Table' @{ FanID = $pair[0]; SensorID = $pair[1] }
        W ("  FanID={0} SensorID={1}  {2}" -f $pair[0], $pair[1], $result)
    }
}

# ---------- 4. 能力表与当前值 ----------
$capabilities = @()
foreach ($className in 'LENOVO_CAPABILITY_DATA_00', 'LENOVO_CAPABILITY_DATA_01', 'LENOVO_CAPABILITY_DATA_02') {
    $capabilities += Dump-DataClass $className
}
Dump-DataClass 'LENOVO_DISCRETE_DATA' | Out-Null
Dump-DataClass 'LENOVO_FEATURE_STATUS_DATA' | Out-Null

W ""
W "===== LENOVO_OTHER_METHOD.GetFeatureValue（按能力表中的 IDs 读取当前值）"
$other = Get-CimInstance -Namespace $ns -ClassName LENOVO_OTHER_METHOD -ErrorAction SilentlyContinue | Select-Object -First 1
$ids = @($capabilities | Where-Object { $null -ne $_.IDs } | ForEach-Object { [uint32]$_.IDs } | Sort-Object -Unique | Select-Object -First 64)
if ($null -eq $other) {
    W "ERR: 无法获取 LENOVO_OTHER_METHOD 实例"
}
elseif ($ids.Count -eq 0) {
    W "  （能力表中没有可用的 IDs，跳过）"
}
else {
    foreach ($id in $ids) {
        W ("  IDs=0x{0:X8}  {1}" -f $id, (Invoke-ReadMethod $other 'GetFeatureValue' @{ IDs = $id }))
    }
}

W ""
W "# done"
$outFile = Join-Path $PSScriptRoot ("probe-result-{0}.txt" -f $modeNames[[int]$modeValue])
$lines | Set-Content -LiteralPath $outFile -Encoding utf8
Write-Host ""
Write-Host "结果已写入：$outFile" -ForegroundColor Green
