<#
  Scenes - ThinkBook 16p G5 IRX 三场景一体化控制 (Windows 11, PowerShell 5.1+)

  三个场景:
    Full  满功率      插电手动选择 (Geek 模式 + 固件满功耗 + 你原来的电源计划)
    Light 带电轻负荷  插电默认 (智能模式, CPU PL1 45W/PL2 65W, GPU 压到最低 TGP, 整机目标约 100W 以内)
    Saver 离电极限省电 电池默认 (省电模式, PL1 28W/PL2 45W, 关睿频, 60Hz, Windows 节能)

  自动规则:
    拔电 -> Saver;  插电 -> Light;  开机登录 -> 按当前供电自动选择。
    手动选了场景后保持到: 下次登录 / 插拔电源。满功率只允许插电使用。

  硬件层使用联想自己的两个标准接口(与 ThinkBook Toolkit 开源项目相同):
    - 性能模式: LenovoProcessManagement 服务命令 163智能/164省电/165性能/172极客
    - 功耗参数: WMI root\WMI LENOVO_OTHER_METHOD.GetFeatureValue / SetFeatureValue
  只在 机型=ThinkBook 16P G5 IRX 且 安装时只读探测全部通过 时才启用硬件层。

  用法 (均自动请求管理员权限):
    Scenes.ps1 -Action Probe       只读探测硬件接口,显示当前值(不改任何东西)
    Scenes.ps1 -Action Preview     只读预览三个场景的目标值与当前值对比
    Scenes.ps1 -Action Install     安装: 计划任务+桌面快捷方式+立即按当前供电套用
    Scenes.ps1 -Action Uninstall   卸载并恢复安装前的性能模式/功耗参数/电源计划/刷新率
    Scenes.ps1 -Action Status      查看状态
    Scenes.ps1 -Action Full|Light|Saver|Auto   手动切换(由快捷方式调用)
#>
param(
    [ValidateSet('Install','Uninstall','Probe','Preview','Status','Auto','Full','Light','Saver','Logon','Guard','Power')]
    [string]$Action = 'Status',
    [switch]$NoPause,
    [switch]$NoElevate   # 仅调试用: 不自动提权
)

# ============================ 场景参数(改完重新运行"安装"即可) ============================
# 硬件表字段: CpuPl1 CpuPl2 CpuTemp(°C) Turbo(睿频时限,只能取固定档) GpuBoost GpuTgp(W) GpuTemp(°C) Dyn(GPU->CPU动态加速) Atpp
$Scenes = @{
    # 满功率 = "安装时你当前的状态"快照: 当时的性能模式、电源计划、固件功耗值、刷新率(不另设数值)
    Full  = @{ Label = '满功率(你现在的状态)'; Its = 'Original'; Overlay = '00000000-0000-0000-0000-000000000000'
               Hw = @{} }
    Light = @{ Label = '带电轻负荷';   Its = 'Intelligent'; Overlay = '00000000-0000-0000-0000-000000000000'
               Hw = @{ CpuPl1=45;  CpuPl2=65;  CpuTemp=95; Turbo=28; GpuBoost=0;  GpuTgp=55;  GpuTemp=87; Dyn=0; Atpp=55 } }
    Saver = @{ Label = '离电极限省电'; Its = 'PowerSaving'; Overlay = '961cc777-2547-4f9d-8174-7d86181b8a7a'
               Hw = @{ CpuPl1=28;  CpuPl2=45;  CpuTemp=90; Turbo=20; GpuBoost=0;  GpuTgp=55;  GpuTemp=87; Dyn=0; Atpp=20 } }
}
$AcDefault = 'Full'   # 插电时自动进入哪个场景: 'Full' (你现在的状态) 或 'Light' (带电轻负荷, 需要固件功耗接口可用才能真正限到 PL1 45W)
$LightHz = 120   # 轻负荷: 刷新率目标(取不超过它的最高档,且至少 LightMinHz;没有合适档位则保持原样)
$LightMinHz = 90
$SaverHz = 60    # 极限省电: 刷新率目标
$SaverBrightness = 35; $SaverDim = 60; $SaverOff = 120; $SaverSleep = 300; $SaverHib = 1800   # 电池供电
$SaverMaxCpuPercent = 60
$VirtualPattern = 'Virtual|ToDesk|Remote|Indirect|Parsec|Sunshine|Spacedesk|Meta'
# 机型硬件安全范围 (取自 Toolkit 对 16p G5 IRX 的设备配置)
$HwRanges = @{ CpuPl1=@(20,150); CpuPl2=@(20,200); CpuTemp=@(70,100); GpuBoost=@(0,25); GpuTgp=@(55,115); GpuTemp=@(75,87); Dyn=@(0,50); Atpp=@(1,95) }
$TurboSteps = @(20,24,28,32,40,48,56,64,80,96,112,128,160)
# ======================================================================================

$ErrorActionPreference = 'Stop'
$DataDir   = Join-Path $env:ProgramData 'LaptopScenes'
$StateFile = Join-Path $DataDir 'state.json'
$LogFile   = Join-Path $DataDir 'log.txt'
$TaskPath  = '\LaptopScenes\'
$PlanLight = '5a0e5a0e-0000-4000-8000-5afe5a0e0002'
$PlanSaver = '5a0e5a0e-0000-4000-8000-5afe5a0e0001'
$BalancedGuid = '381b4222-f694-41f0-9685-ff5bb260df2e'
$HighPerfGuid = '8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c'
$ItsKey = 'HKLM:\SYSTEM\CurrentControlSet\Services\LenovoProcessManagement\Performance\PowerSlider'
$ItsCommands = @{ Intelligent = 163; PowerSaving = 164; Performance = 165; Geek = 172 }
$ItsValues   = @{ 0 = 'Intelligent'; 1 = 'PowerSaving'; 3 = 'Performance'; 4 = 'Geek' }
$FeatureIds  = [ordered]@{ CpuPl1 = 0x01020000; CpuPl2 = 0x01010000; CpuTemp = 0x01040000; Turbo = 0x01070000;
                           GpuBoost = 0x02010000; GpuTgp = 0x02020000; GpuTemp = 0x02030000; Dyn = 0x020B0000; Atpp = 0x02040000 }
$TgpOffset = 55   # 16p G5 IRX: 写入原始值 = 显示值 - 55 (取自 Toolkit 设备配置)

function Test-Admin {
    ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}
function Write-Log([string]$msg) {
    Write-Host $msg
    try {
        if (-not (Test-Path $DataDir)) { New-Item -ItemType Directory -Path $DataDir -Force | Out-Null }
        if ((Test-Path $LogFile) -and (Get-Item $LogFile).Length -gt 300KB) { Remove-Item $LogFile -Force }
        Add-Content -Path $LogFile -Value ('{0:yyyy-MM-dd HH:mm:ss} [{1}] {2}' -f (Get-Date), $Action, $msg) -Encoding UTF8
    } catch {}
}
function Exit-Pause([int]$code = 0) {
    if (-not $NoPause -and [Environment]::UserInteractive -and ($Action -in 'Install','Uninstall','Status','Probe','Preview')) { Read-Host '按回车键关闭' | Out-Null }
    exit $code
}

if ($Action -ne 'Status' -and -not $NoElevate -and -not (Test-Admin)) {
    $argList = '-NoProfile -ExecutionPolicy Bypass -File "{0}" -Action {1}' -f $PSCommandPath, $Action
    try { Start-Process powershell.exe -Verb RunAs -ArgumentList $argList -Wait } catch { Write-Host '需要管理员权限,已取消。' }
    exit
}

# ---------------------------------- 状态文件 ----------------------------------
function ConvertTo-Hash($o) {
    if ($null -eq $o) { return $null }
    $h = @{}; foreach ($p in $o.PSObject.Properties) { $h[$p.Name] = $p.Value }; $h
}
function Get-State {
    $s = @{ override = ''; originalPlan = ''; originalIts = ''; itsEnabled = $false; hwEnabled = $false; lastAc = $true; hwOriginal = $null; refresh = @() }
    if (Test-Path $StateFile) {
        try {
            $j = Get-Content $StateFile -Raw -Encoding UTF8 | ConvertFrom-Json
            foreach ($k in @($s.Keys)) { if ($j.PSObject.Properties.Name -contains $k) { $s[$k] = $j.$k } }
            if ($s.hwOriginal) { $s.hwOriginal = ConvertTo-Hash $s.hwOriginal }
        } catch {}
    }
    $s
}
function Save-State($s) {
    if (-not (Test-Path $DataDir)) { New-Item -ItemType Directory -Path $DataDir -Force | Out-Null }
    $s | ConvertTo-Json -Depth 5 | Set-Content -Path $StateFile -Encoding UTF8
}

# ---------------------------------- 原生接口(刷新率/电源覆盖层) ----------------------------------
if (-not ('SSNative' -as [type])) {
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public class SSNative {
  [DllImport("powrprof.dll")] public static extern uint PowerSetActiveOverlayScheme(Guid g);
  [DllImport("powrprof.dll")] public static extern uint PowerGetEffectiveOverlayScheme(out Guid g);
  [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
  public struct DISPLAY_DEVICE {
    public int cb;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string DeviceName;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string DeviceString;
    public int StateFlags;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string DeviceID;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=128)] public string DeviceKey;
  }
  [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
  public struct DEVMODE {
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string dmDeviceName;
    public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
    public int dmFields;
    public int dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
    public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
    [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string dmFormName;
    public short dmLogPixels;
    public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency, dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
  }
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern bool EnumDisplayDevices(string d, int i, ref DISPLAY_DEVICE dd, int f);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern bool EnumDisplaySettings(string d, int m, ref DEVMODE dm);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int ChangeDisplaySettingsEx(string d, ref DEVMODE dm, IntPtr hwnd, uint flags, IntPtr lp);
}
'@
}

# ================================== 硬件层(联想接口) ==================================
function Test-Model {
    $v = ''; $m = ''
    try { $v = [string](Get-CimInstance Win32_ComputerSystemProduct).Version } catch {}
    try { $m = [string](Get-CimInstance Win32_ComputerSystem).Model } catch {}
    ($v -match 'ThinkBook\s*16P\s*G5\s*IRX') -or ($m -match '^21N[56]')
}
function Get-LenovoOther {
    $all = @(Get-CimInstance -Namespace root\wmi -ClassName LENOVO_OTHER_METHOD -ErrorAction Stop)
    $act = @($all | Where-Object { $null -eq $_.Active -or $_.Active })
    if ($act.Count -gt 0) { $act[0] } elseif ($all.Count -gt 0) { $all[0] } else { throw '没有 LENOVO_OTHER_METHOD 实例' }
}
function Read-Feature($other, [uint32]$id) {
    $r = Invoke-CimMethod -InputObject $other -MethodName GetFeatureValue -Arguments @{ IDs = $id } -ErrorAction Stop
    foreach ($n in 'Value','Data','value','data') { if ($null -ne $r.$n) { return [int]$r.$n } }
    throw ('GetFeatureValue(0x{0:X8}) 没有返回值' -f $id)
}
function Write-Feature($other, [uint32]$id, [int]$raw) {
    $r = Invoke-CimMethod -InputObject $other -MethodName SetFeatureValue -Arguments @{ IDs = $id; value = [uint32]$raw } -ErrorAction Stop
    if ($null -ne $r.ReturnValue -and [uint32]$r.ReturnValue -ne 0) { throw ('SetFeatureValue(0x{0:X8}) ReturnValue=0x{1:X8}' -f $id, [uint32]$r.ReturnValue) }
}
function Read-HwTable {
    $other = Get-LenovoOther
    $t = [ordered]@{}
    foreach ($k in $FeatureIds.Keys) {
        $v = Read-Feature $other $FeatureIds[$k]
        if ($k -eq 'GpuTgp') { $v = $v + $TgpOffset }
        $t[$k] = $v
    }
    $t
}
function Test-HwTable($t) {
    foreach ($k in $t.Keys) {
        $v = $t[$k]; if ($null -eq $v) { continue }
        if ($k -eq 'Turbo') { if ($TurboSteps -notcontains [int]$v) { throw "睿频时限 $v 不是允许的档位" }; continue }
        if ($HwRanges.ContainsKey($k)) { $lo,$hi = $HwRanges[$k]; if ([int]$v -lt $lo -or [int]$v -gt $hi) { throw "$k=$v 超出安全范围 [$lo,$hi]" } }
    }
}
function Get-ItsCurrent {
    $p = Get-ItemProperty $ItsKey -ErrorAction Stop
    $cap = [int]$p.ITS_FN_Capability
    $v = if ($cap -band 0x10) { [int]$p.ITS_CurrentSettingV } else { [int]$p.ITS_CurrentSetting }
    if ($ItsValues.ContainsKey($v)) { $ItsValues[$v] } else { "Unknown($v)" }
}
function Test-ItsPath {
    try { $p = Get-ItemProperty $ItsKey -ErrorAction Stop; return ([int]$p.Version -ge 8192) } catch { return $false }
}
function Set-Its([string]$name) {
    if (-not $ItsCommands.ContainsKey($name)) { throw "未知性能模式 $name" }
    if ((Get-ItsCurrent) -eq $name) { Write-Log "性能模式已是 $name"; return }
    Add-Type -AssemblyName System.ServiceProcess
    $sc = New-Object System.ServiceProcess.ServiceController('LenovoProcessManagement')
    try { $sc.ExecuteCommand($ItsCommands[$name]) } finally { $sc.Dispose() }
    for ($i = 0; $i -lt 12; $i++) { Start-Sleep -Milliseconds 500; if ((Get-ItsCurrent) -eq $name) { Write-Log "性能模式 -> $name"; return } }
    Write-Log "警告: 已发出 $name 命令,但 6 秒内未确认模式变化(当前 $(Get-ItsCurrent))。"
}
function Write-HwTable($target, [switch]$SkipValidate) {
    # 只写与当前不同的项;返回写完后仍不一致的项数
    if (-not $SkipValidate) { Test-HwTable $target }
    $other = Get-LenovoOther
    $current = Read-HwTable
    foreach ($k in $FeatureIds.Keys) {
        if ($null -eq $target[$k]) { continue }
        if ([int]$current[$k] -eq [int]$target[$k]) { continue }
        $raw = [int]$target[$k]; if ($k -eq 'GpuTgp') { $raw = $raw - $TgpOffset }
        Write-Feature $other $FeatureIds[$k] $raw
        Write-Log ("  {0}: {1} -> {2}" -f $k, $current[$k], $target[$k])
    }
    Start-Sleep -Milliseconds 800
    $after = Read-HwTable; $bad = @()
    foreach ($k in $FeatureIds.Keys) { if ($null -ne $target[$k] -and [int]$after[$k] -ne [int]$target[$k]) { $bad += ('{0}(目标{1}/实际{2})' -f $k, $target[$k], $after[$k]) } }
    if ($bad.Count -gt 0) { Write-Log ('  未生效/被固件钳位: ' + ($bad -join ', ')) }
    return $bad.Count
}
function Apply-Hardware([string]$scene) {
    $state = Get-State
    $sc = $Scenes[$scene]
    # 1) 性能模式(联想服务命令,与 Fn+Q 同一条路)
    if ($state.itsEnabled) {
        $its = $sc.Its
        if ($its -eq 'Original') { $its = $state.originalIts; if ($its -notin 'Performance','Geek','Intelligent') { $its = 'Performance' } }
        try { Set-Its $its } catch { Write-Log ('性能模式切换出错: ' + $_.Exception.Message) }
    } else { Write-Log '性能模式接口未启用(机型不符或接口不可用),只套用 Windows 层。' }
    # 2) 固件功耗参数(WMI, 仅探测通过时启用)
    if (-not $state.hwEnabled) { return }
    $table = if ($scene -eq 'Full') { $state.hwOriginal } else { $sc.Hw }
    if (-not $table -or $table.Count -eq 0) { return }
    try {
        Start-Sleep -Seconds 2
        for ($i = 1; $i -le 3; $i++) { if ((Write-HwTable $table -SkipValidate:($scene -eq 'Full')) -eq 0) { break }; Start-Sleep -Seconds 2 }
    } catch { Write-Log ('功耗参数写入出错(已停止,Windows 层和性能模式不受影响): ' + $_.Exception.Message) }
}

# ================================== Windows 层 ==================================
function Invoke-Powercfg { & powercfg.exe @args 2>&1 | Out-Null; return $LASTEXITCODE }
function Get-ActiveScheme {
    $m = [regex]::Match((& powercfg.exe /getactivescheme | Out-String), '[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}')
    if ($m.Success) { $m.Value.ToLower() } else { $null }
}
function Test-Scheme([string]$guid) { if (-not $guid) { return $false }; ((& powercfg.exe /list | Out-String) -match [regex]::Escape($guid)) }
function Set-Val([string]$plan, [string]$sub, [string]$setting, $ac, $dc) {
    if ($null -ne $ac) { [void](Invoke-Powercfg /setacvalueindex $plan $sub $setting ([string]$ac)) }
    if ($null -ne $dc) { [void](Invoke-Powercfg /setdcvalueindex $plan $sub $setting ([string]$dc)) }
}
function Set-Overlay([string]$guid) {
    try { $rc = [SSNative]::PowerSetActiveOverlayScheme([Guid]$guid); if ($rc -ne 0) { Write-Log "电源模式滑块返回码 $rc(可忽略)" } }
    catch { Write-Log "电源模式滑块不可用: $($_.Exception.Message)" }
}
function Ensure-Plan([string]$plan, [string]$name, [string]$desc) {
    if (-not (Test-Scheme $plan)) {
        $src = $BalancedGuid; if (-not (Test-Scheme $src)) { $src = 'SCHEME_BALANCED' }
        if ((Invoke-Powercfg -duplicatescheme $src $plan) -ne 0 -or -not (Test-Scheme $plan)) { throw "创建电源计划失败: $name" }
        [void](Invoke-Powercfg /changename $plan $name $desc)
    }
}
function Configure-Plans {
    $PROC = '54533251-82be-4824-96c1-47b60b740d00'; $VID = '7516b95f-f776-4464-8c53-06167f40cc99'; $SLP = '238c9fa8-0aad-41ed-83f4-97be242c8f20'
    # --- 带电轻负荷计划 ---
    Ensure-Plan $PlanLight '带电轻负荷 (Scenes)' '插电轻度办公/学习: 平衡为底'
    Set-Val $PlanLight $PROC '893dee8e-2bef-41e0-89c6-b55d0929964c' 5 5      # 最小处理器状态
    Set-Val $PlanLight $PROC 'bc5038f7-23e0-4960-96da-33abaf5935ec' 100 100  # 最大处理器状态(由硬件 PL 限功耗)
    Set-Val $PlanLight $PROC '36687f9e-e3a5-4dbf-b1dc-15eb381c6863' 50 70    # EPP
    Set-Val $PlanLight $PROC '36687f9e-e3a5-4dbf-b1dc-15eb381c6864' 50 70
    Set-Val $PlanLight '501a4d13-42af-4429-9fd1-a8218c268e20' 'ee12f906-d277-404b-b6da-e5fa1a576df5' 1 2   # PCIe 省电
    Set-Val $PlanLight '2a737441-1930-4402-8d77-b2bebba308a3' '48e6b7a6-50f5-4782-a5d4-53bb8f07e226' 1 1
    # --- 离电极限省电计划 ---
    Ensure-Plan $PlanSaver '离电极限省电 (Scenes)' '电池供电: 关睿频/限频/省电优先'
    Set-Val $PlanSaver $PROC 'be337238-0d82-4146-a960-4f3749d470c7' 0 0     # 睿频 = 禁用
    Set-Val $PlanSaver $PROC '36687f9e-e3a5-4dbf-b1dc-15eb381c6863' 100 100
    Set-Val $PlanSaver $PROC '36687f9e-e3a5-4dbf-b1dc-15eb381c6864' 100 100
    Set-Val $PlanSaver $PROC 'bc5038f7-23e0-4960-96da-33abaf5935ec' $SaverMaxCpuPercent $SaverMaxCpuPercent
    Set-Val $PlanSaver $PROC '893dee8e-2bef-41e0-89c6-b55d0929964c' 5 5
    Set-Val $PlanSaver $VID 'aded5e82-b909-4619-9949-f5d71dac0bcb' $null $SaverBrightness
    Set-Val $PlanSaver $VID '17aaa29b-8b43-4b94-aafe-35f64daaf1ee' $null $SaverDim
    Set-Val $PlanSaver $VID '3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e' $null $SaverOff
    Set-Val $PlanSaver $SLP '29f6c1db-86da-48c5-9fdb-f2b67b1f44da' $null $SaverSleep
    Set-Val $PlanSaver $SLP '9d7815a6-7ee4-497e-8888-515a05f02364' $null $SaverHib
    Set-Val $PlanSaver '501a4d13-42af-4429-9fd1-a8218c268e20' 'ee12f906-d277-404b-b6da-e5fa1a576df5' 2 2
    Set-Val $PlanSaver '19cbb8fa-5279-450e-9fac-8a3d5fedd0c1' '12bbebe6-58d6-4636-95bb-3217ef867c1a' $null 3
    Set-Val $PlanSaver '2a737441-1930-4402-8d77-b2bebba308a3' '48e6b7a6-50f5-4782-a5d4-53bb8f07e226' 1 1
    Set-Val $PlanSaver 'de830923-a562-41af-a086-e3a2c6bad2da' 'e69653ca-cf7f-4f05-aa73-cb833fa90ad4' $null 100
}

# ---- 刷新率 ----
function Get-RealDisplays {
    $res = @()
    for ($i = 0; $i -lt 16; $i++) {
        $d = New-Object SSNative+DISPLAY_DEVICE; $d.cb = [Runtime.InteropServices.Marshal]::SizeOf($d)
        if (-not [SSNative]::EnumDisplayDevices($null, $i, [ref]$d, 0)) { break }
        if (($d.StateFlags -band 1) -and ($d.DeviceString -notmatch $VirtualPattern)) { $res += $d.DeviceName }
    }
    $res
}
function Get-Mode([string]$dev, [int]$idx) {
    $m = New-Object SSNative+DEVMODE; $m.dmSize = [int16][Runtime.InteropServices.Marshal]::SizeOf($m)
    if ([SSNative]::EnumDisplaySettings($dev, $idx, [ref]$m)) { return $m }; return $null
}
function Set-Hz([string]$dev, [int]$hz) {
    $m = Get-Mode $dev (-1); if ($null -eq $m) { return $false }
    $m.dmDisplayFrequency = $hz; $m.dmFields = $m.dmFields -bor 0x400000
    if ([SSNative]::ChangeDisplaySettingsEx($dev, [ref]$m, [IntPtr]::Zero, 2, [IntPtr]::Zero) -ne 0) { return $false }   # CDS_TEST
    return ([SSNative]::ChangeDisplaySettingsEx($dev, [ref]$m, [IntPtr]::Zero, 1, [IntPtr]::Zero) -eq 0)
}
function Restore-Refresh {
    $state = Get-State
    foreach ($e in @($state.refresh)) {
        if ($null -eq $e -or -not $e.dev) { continue }
        if (Set-Hz $e.dev ([int]$e.hz)) { Write-Log "刷新率还原 $($e.dev) -> $($e.hz)Hz" } else { Write-Log "刷新率还原失败 $($e.dev)" }
    }
    $state.refresh = @(); Save-State $state
}
function Limit-Refresh([int]$targetHz, [int]$minHz) {
    $state = Get-State; $saved = @($state.refresh)
    $devs = @(Get-RealDisplays)
    if ($devs.Count -eq 0) { Write-Log '刷新率: 没有枚举到可调的显示器(任务没有桌面会话?),已跳过。' }
    foreach ($dev in $devs) {
        $cur = Get-Mode $dev (-1); if ($null -eq $cur) { Write-Log "刷新率: $dev 读不到当前模式,跳过。"; continue }
        $best = 0; $rates = @()
        for ($k = 0; $k -lt 800; $k++) {
            $mm = Get-Mode $dev $k; if ($null -eq $mm) { break }
            if ($mm.dmPelsWidth -eq $cur.dmPelsWidth -and $mm.dmPelsHeight -eq $cur.dmPelsHeight) {
                $rates += $mm.dmDisplayFrequency
                if ($mm.dmDisplayFrequency -le $targetHz -and $mm.dmDisplayFrequency -gt $best) { $best = $mm.dmDisplayFrequency }
            }
        }
        Write-Log ("刷新率: {0} 当前 {1}x{2}@{3}Hz, 可选档位 [{4}], 目标 <= {5}Hz, 选中 {6}Hz" -f $dev, $cur.dmPelsWidth, $cur.dmPelsHeight, $cur.dmDisplayFrequency, (($rates | Sort-Object -Unique) -join ','), $targetHz, $best)
        if ($best -lt $minHz -or $best -le 0 -or $best -eq $cur.dmDisplayFrequency) { continue }
        $orig = $cur.dmDisplayFrequency
        if (Set-Hz $dev $best) {
            if (-not ($saved | Where-Object { $_.dev -eq $dev })) { $saved += [pscustomobject]@{ dev = $dev; hz = $orig } }
            Write-Log "刷新率 $dev : ${orig}Hz -> ${best}Hz"
        } else { Write-Log "刷新率 $dev 切换失败(已跳过)" }
    }
    $state.refresh = @($saved); Save-State $state
}

function Apply-Windows([string]$scene) {
    $state = Get-State
    Configure-Plans
    switch ($scene) {
        'Full' {
            $plan = $state.originalPlan
            if (-not (Test-Scheme $plan) -or $plan -eq $PlanLight -or $plan -eq $PlanSaver) { $plan = $HighPerfGuid; if (-not (Test-Scheme $plan)) { $plan = $BalancedGuid } }
            [void](Invoke-Powercfg /setactive $plan)
            Set-Overlay $Scenes.Full.Overlay
            try { Restore-Refresh } catch { Write-Log "刷新率还原出错: $($_.Exception.Message)" }
        }
        'Light' {
            [void](Invoke-Powercfg /setactive $PlanLight)
            Set-Overlay $Scenes.Light.Overlay
            try { Restore-Refresh; Limit-Refresh $LightHz $LightMinHz } catch { Write-Log "刷新率处理出错: $($_.Exception.Message)" }
        }
        'Saver' {
            [void](Invoke-Powercfg /setactive $PlanSaver)
            Set-Overlay $Scenes.Saver.Overlay
            try { Limit-Refresh $SaverHz 0 } catch { Write-Log "刷新率处理出错: $($_.Exception.Message)" }
        }
    }
}

function Test-OnAc {
    try { Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop; $p = [string][System.Windows.Forms.SystemInformation]::PowerStatus.PowerLineStatus
          if ($p -eq 'Online') { return $true }; if ($p -eq 'Offline') { return $false } } catch {}
    try { $b = Get-CimInstance Win32_Battery -ErrorAction Stop | Select-Object -First 1; if ($b) { return (-not ($b.BatteryStatus -in 1, 4, 5)) } } catch {}
    return $true
}
function Apply-Scene([string]$scene) {
    Write-Log ('==> 场景: {0} ({1})' -f $scene, $Scenes[$scene].Label)
    Apply-Windows $scene     # 先套 Windows 层(电源计划/刷新率),再套硬件层
    Apply-Hardware $scene
    Write-Log ('场景 {0} 已套用。' -f $Scenes[$scene].Label)
}
function Get-AutoScene { if (Test-OnAc) { $AcDefault } else { 'Saver' } }

# ================================== 计划任务 / 快捷方式 ==================================
function New-TaskXml([string]$triggers, [string]$arg, [string]$sid) {
    $psArgs = [Security.SecurityElement]::Escape(('-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "{0}" -Action {1} -NoPause' -f (Join-Path $DataDir 'Scenes.ps1'), $arg))
@"
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <RegistrationInfo><Description>LaptopScenes: $arg</Description></RegistrationInfo>
  <Triggers>$triggers</Triggers>
  <Principals><Principal id="Author"><UserId>$sid</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>Queue</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <AllowHardTerminate>true</AllowHardTerminate>
    <StartWhenAvailable>true</StartWhenAvailable>
    <AllowStartOnDemand>true</AllowStartOnDemand>
    <Enabled>true</Enabled>
    <Hidden>true</Hidden>
    <ExecutionTimeLimit>PT5M</ExecutionTimeLimit>
  </Settings>
  <Actions Context="Author"><Exec><Command>powershell.exe</Command><Arguments>$psArgs</Arguments></Exec></Actions>
</Task>
"@
}
$TaskNames = 'Logon','Resume','Power','Auto','Full','Light','Saver'
function Register-AllTasks {
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $logon = '<LogonTrigger><Enabled>true</Enabled><UserId>{0}</UserId><Delay>PT15S</Delay></LogonTrigger>' -f $sid
    function Ev([string]$provider, [int]$id, [string]$delay) {
        $q = "<QueryList><Query Id=`"0`" Path=`"System`"><Select Path=`"System`">*[System[Provider[@Name='$provider'] and EventID=$id]]</Select></Query></QueryList>"
        '<EventTrigger><Enabled>true</Enabled><Delay>{0}</Delay><Subscription>{1}</Subscription></EventTrigger>' -f $delay, [Security.SecurityElement]::Escape($q)
    }
    $defs = @(
        @{ N = 'Logon';  T = $logon;                                          A = 'Logon' },   # 登录: 清除手动选择,按供电自动选
        @{ N = 'Resume'; T = (Ev 'Microsoft-Windows-Power-Troubleshooter' 1 'PT5S'); A = 'Guard' },  # 睡眠唤醒: 重新套用
        @{ N = 'Power';  T = (Ev 'Microsoft-Windows-Kernel-Power' 105 'PT3S');       A = 'Power' },  # 插拔电源
        @{ N = 'Auto';   T = ''; A = 'Auto' }, @{ N = 'Full'; T = ''; A = 'Full' },
        @{ N = 'Light';  T = ''; A = 'Light' }, @{ N = 'Saver'; T = ''; A = 'Saver' }
    )
    foreach ($d in $defs) { Register-ScheduledTask -TaskName $d.N -TaskPath $TaskPath -Xml (New-TaskXml $d.T $d.A $sid) -Force | Out-Null }
}
function Unregister-AllTasks {
    foreach ($n in $TaskNames) { try { Unregister-ScheduledTask -TaskName $n -TaskPath $TaskPath -Confirm:$false -ErrorAction Stop } catch {} }
    try { $svc = New-Object -ComObject Schedule.Service; $svc.Connect(); $svc.GetFolder('\').DeleteFolder('LaptopScenes', 0) } catch {}
}
$ShortcutDefs = @(
    @{ File = '满功率(插电).lnk';      Task = 'Full';  Key = 'CTRL+ALT+1'; Tip = '恢复安装时你当时的状态(性能模式/电源计划/刷新率)' },
    @{ File = '带电轻负荷.lnk';        Task = 'Light'; Key = 'CTRL+ALT+2'; Tip = '插电轻度办公: 智能模式 + 轻负荷电源计划' },
    @{ File = '离电极限省电.lnk';      Task = 'Saver'; Key = 'CTRL+ALT+3'; Tip = '省电模式 + 关睿频 + 60Hz + Windows 节能' },
    @{ File = '场景自动(恢复默认).lnk'; Task = 'Auto';  Key = 'CTRL+ALT+0'; Tip = '按当前供电自动选择: 插电=满功率, 电池=极限省电' }
)
function New-Shortcuts {
    $ws = New-Object -ComObject WScript.Shell; $desk = [Environment]::GetFolderPath('Desktop')
    foreach ($d in $ShortcutDefs) {
        $l = $ws.CreateShortcut((Join-Path $desk $d.File))
        $l.TargetPath = "$env:WINDIR\System32\schtasks.exe"; $l.Arguments = '/run /tn "{0}{1}"' -f $TaskPath, $d.Task
        $l.WindowStyle = 7; $l.Description = $d.Tip; $l.Hotkey = $d.Key; $l.IconLocation = "$env:WINDIR\System32\powercpl.dll,0"; $l.Save()
    }
}
function Remove-Shortcuts {
    $desk = [Environment]::GetFolderPath('Desktop')
    foreach ($d in $ShortcutDefs) { Remove-Item -LiteralPath (Join-Path $desk $d.File) -Force -ErrorAction SilentlyContinue }
}

# ================================== 动作入口 ==================================
function Show-Probe {
    Write-Host ''
    $okModel = Test-Model
    Write-Host ('机型识别         : {0}  ({1})' -f $(if ($okModel) { '匹配 ThinkBook 16p G5 IRX' } else { '不匹配!硬件层不会启用' }), (Get-CimInstance Win32_ComputerSystemProduct).Version)
    $okIts = Test-ItsPath
    Write-Host ('性能模式接口     : {0}' -f $(if ($okIts) { '可用 (LenovoProcessManagement, 当前=' + (Get-ItsCurrent) + ')' } else { '不可用' }))
    $okWmi = $false
    try {
        $t = Read-HwTable; $okWmi = $true
        Write-Host '功耗参数(固件当前值,读取成功):'
        foreach ($k in $t.Keys) { Write-Host ('   {0,-9} = {1}' -f $k, $t[$k]) }
    } catch { Write-Host ('功耗参数读取失败 : ' + $_.Exception.Message + (' (没有管理员权限也会这样)')) }
    Write-Host ''
    Write-Host ('性能模式切换     : {0}' -f $(if ($okModel -and $okIts) { '可启用(Fn+Q 同一条路: 省电/智能/性能/极客)' } else { '不启用' }))
    Write-Host ('固件功耗参数     : {0}' -f $(if ($okModel -and $okWmi) { '可启用(PL1/PL2/TGP 精调)' } else { '不启用(不影响性能模式和 Windows 层)' }))
    return @{ Its = [bool]($okModel -and $okIts); Hw = [bool]($okModel -and $okWmi) }
}
function Show-Preview {
    $cur = $null; try { $cur = Read-HwTable } catch { Write-Host '(未能读取当前固件值,只显示目标值;需管理员权限才能读取)' }
    Write-Host ''
    '{0,-9} {1,10} {2,10} {3,10} {4,10}' -f '参数', '当前', '满功率', '带电轻负荷', '极限省电' | Write-Host
    foreach ($k in $FeatureIds.Keys) {
        '{0,-9} {1,10} {2,10} {3,10} {4,10}' -f $k, $(if ($cur) { $cur[$k] } else { '-' }), $Scenes.Full.Hw[$k], $Scenes.Light.Hw[$k], $Scenes.Saver.Hw[$k] | Write-Host
    }
    '{0,-9} {1,10} {2,10} {3,10} {4,10}' -f '性能模式', $(try { Get-ItsCurrent } catch { '-' }), $Scenes.Full.Its, $Scenes.Light.Its, $Scenes.Saver.Its | Write-Host
    foreach ($s in 'Full','Light','Saver') { Test-HwTable $Scenes[$s].Hw }
    Write-Host ''; Write-Host '三个场景的目标值都在机型安全范围内。'
}
function Do-Install {
    if (-not (Test-Path $DataDir)) { New-Item -ItemType Directory -Path $DataDir -Force | Out-Null }
    $state = Get-State
    foreach ($s in 'Full','Light','Saver') { Test-HwTable $Scenes[$s].Hw }

    # 迁移旧版 SuperSaver (如果装过)
    foreach ($n in 'Logon','Guard','Perf','Saver') { try { Unregister-ScheduledTask -TaskName $n -TaskPath '\SuperSaver\' -Confirm:$false -ErrorAction Stop } catch {} }
    $old = Join-Path $env:ProgramData 'SuperSaver\state.json'
    if (-not $state.originalPlan -and (Test-Path $old)) { try { $o = (Get-Content $old -Raw | ConvertFrom-Json).original; if ($o) { $state.originalPlan = $o } } catch {} }

    Write-Host '--- 只读探测硬件接口 ---'
    $probe = Show-Probe
    $state.itsEnabled = $probe.Its
    $state.hwEnabled = $probe.Hw
    # 记录安装前(=你现在)的状态: 它就是"满功率"场景,卸载时原样恢复
    if ($probe.Its -and (-not $state.originalIts)) { $state.originalIts = Get-ItsCurrent }
    if ($probe.Hw -and (-not $state.hwOriginal)) { $state.hwOriginal = Read-HwTable }
    $active = Get-ActiveScheme
    if ($active -and $active -ne $PlanLight -and $active -ne $PlanSaver) { $state.originalPlan = $active }
    $state.override = ''
    Save-State $state

    Copy-Item -LiteralPath $PSCommandPath -Destination (Join-Path $DataDir 'Scenes.ps1') -Force
    Register-AllTasks; New-Shortcuts
    $state = Get-State; $state.lastAc = Test-OnAc; Save-State $state
    Apply-Scene (Get-AutoScene)
    Write-Log ''
    Write-Log '安装完成。桌面有 4 个快捷方式(带全局热键):'
    Write-Log '  Ctrl+Alt+1 满功率(插电)   Ctrl+Alt+2 带电轻负荷   Ctrl+Alt+3 离电极限省电   Ctrl+Alt+0 自动'
    Write-Log ('拔电自动进入极限省电;插电自动进入"{0}";手动选择保持到下次登录或插拔电源。' -f $Scenes[$AcDefault].Label)
}
function Do-Uninstall {
    Unregister-AllTasks; Remove-Shortcuts
    $state = Get-State
    $plan = $state.originalPlan
    if (-not (Test-Scheme $plan) -or $plan -eq $PlanLight -or $plan -eq $PlanSaver) { $plan = $BalancedGuid }
    [void](Invoke-Powercfg /setactive $plan)
    Set-Overlay '00000000-0000-0000-0000-000000000000'
    try { Restore-Refresh } catch {}
    foreach ($p in $PlanLight, $PlanSaver) { if (Test-Scheme $p) { [void](Invoke-Powercfg /delete $p) } }
    if ($state.itsEnabled -and $state.originalIts) {
        try { Set-Its $state.originalIts; Write-Log "已恢复安装前的性能模式($($state.originalIts))。" }
        catch { Write-Log ('恢复性能模式出错: ' + $_.Exception.Message + ' —— 按 Fn+Q 手动切回即可。') }
    }
    if ($state.hwEnabled -and $state.hwOriginal) {
        try {
            Start-Sleep -Seconds 2
            $t = @{}; foreach ($k in $FeatureIds.Keys) { $t[$k] = [int]$state.hwOriginal[$k] }
            for ($i = 1; $i -le 3; $i++) { if ((Write-HwTable $t -SkipValidate) -eq 0) { break }; Start-Sleep -Seconds 2 }
            Write-Log '已恢复安装前的固件功耗参数。'
        } catch { Write-Log ('恢复功耗参数出错: ' + $_.Exception.Message + ' —— 在 Fn+Q 切一下模式即可让固件回到该模式默认值。') }
    }
    Write-Log "已卸载,电源计划恢复为 $plan。"
    Remove-Item -LiteralPath $StateFile -Force -ErrorAction SilentlyContinue
}
function Do-Status {
    $s = Get-State; $active = Get-ActiveScheme
    Write-Host ''
    Write-Host ('供电             : {0}' -f $(if (Test-OnAc) { '外接电源' } else { '电池' }))
    Write-Host ('手动选择的场景   : {0}' -f $(if ($s.override) { $Scenes[$s.override].Label + ' (到下次登录/插拔电源)' } else { '无(自动)' }))
    Write-Host ('性能模式切换     : {0}   固件功耗精调: {1}' -f $(if ($s.itsEnabled) { '启用' } else { '未启用' }), $(if ($s.hwEnabled) { '启用' } else { '未启用' }))
    Write-Host ('性能模式         : {0}' -f $(try { Get-ItsCurrent } catch { '读取失败' }))
    $pn = switch ($active) { $PlanLight { '带电轻负荷' } $PlanSaver { '离电极限省电' } default { '其他(' + $active + ')' } }
    Write-Host ('Windows 电源计划 : {0}' -f $pn)
    Write-Host ('原电源计划       : {0}' -f $s.originalPlan)
    foreach ($n in $TaskNames) { $t = Get-ScheduledTask -TaskPath $TaskPath -TaskName $n -ErrorAction SilentlyContinue; Write-Host ('计划任务 {0,-7}: {1}' -f $n, $(if ($t) { $t.State } else { '未安装' })) }
    if (Test-Path $LogFile) { Write-Host ''; Write-Host '--- 最近日志 ---'; Get-Content $LogFile -Tail 10 -Encoding UTF8 }
}

try {
    switch ($Action) {
        'Probe'     { [void](Show-Probe) }
        'Preview'   { Show-Preview }
        'Install'   { Do-Install }
        'Uninstall' { Do-Uninstall }
        'Status'    { Do-Status }
        'Auto'      { $s = Get-State; $s.override = ''; $s.lastAc = Test-OnAc; Save-State $s; Apply-Scene (Get-AutoScene) }
        'Logon'     { $s = Get-State; $s.override = ''; $s.lastAc = Test-OnAc; Save-State $s
                      Apply-Scene (Get-AutoScene); Start-Sleep -Seconds 45     # 联想软件开机后可能改回,再补一次
                      if (-not (Get-State).override) { Apply-Scene (Get-AutoScene) } }
        'Guard'     { $s = Get-State; $sc = if ($s.override) { $s.override } else { Get-AutoScene }
                      if ($sc -eq 'Full' -and -not (Test-OnAc)) { $sc = 'Saver'; $s.override = ''; Save-State $s }
                      Apply-Scene $sc }
        'Power'     { $s = Get-State; $ac = Test-OnAc
                      if ($ac -ne [bool]$s.lastAc) { $s.override = ''; $s.lastAc = $ac; Save-State $s; Apply-Scene (Get-AutoScene) }   # 供电来源真的变了
                      else { $sc = if ($s.override) { $s.override } else { Get-AutoScene }; Apply-Scene $sc } }
        { $_ -in 'Full','Light','Saver' } {
            if ($Action -eq 'Full' -and -not (Test-OnAc)) { Write-Log '满功率需要插电,当前是电池供电,改用极限省电。'; $Action = 'Saver' }
            $s = Get-State; $s.override = $Action; $s.lastAc = Test-OnAc; Save-State $s; Apply-Scene $Action }
    }
} catch {
    Write-Log ('出错: ' + $_.Exception.Message)
    Exit-Pause 1
}
Exit-Pause 0
