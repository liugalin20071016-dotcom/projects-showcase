# SIFA Wireless - 编译全部固件并整理到 release\firmware（可重复执行）。
# 用法（PowerShell 7 或 Windows PowerShell）：
#   .\scripts\build-firmware.ps1            # 全部目标
#   .\scripts\build-firmware.ps1 -Only tx_xiao,rx_dongle
# 需要：NCS v3.4.3（见 docs\02-构建与烧录.md）；dongle 的 DFU 包需要 nrfutil + nrf5sdk-tools。
param([string[]]$Only = @())
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'env.ps1')

$targets = @(
  @{ name = 'tx_xiao';      app = 'transmitter'; board = 'xiao_ble/nrf52840';             out = 'SIFA-pedal-xiao.uf2' },
  @{ name = 'tx_xiao_sense'; app = 'transmitter'; board = 'xiao_ble/nrf52840/sense';     out = 'SIFA-pedal-xiao-sense.uf2' },
  @{ name = 'tx_promicro'; app = 'transmitter'; board = 'promicro_nrf52840/nrf52840/uf2'; out = 'SIFA-pedal-promicro.uf2' },
  @{ name = 'rx_dongle';    app = 'receiver';    board = 'nrf52840dongle/nrf52840';       out = 'SIFA-receiver-dongle.zip' },
  @{ name = 'rx_xiao';      app = 'receiver';    board = 'xiao_ble/nrf52840';             out = 'SIFA-receiver-xiao.uf2' },
  @{ name = 'rx_promicro';  app = 'receiver';    board = 'promicro_nrf52840/nrf52840/uf2'; out = 'SIFA-receiver-promicro.uf2' }
)
if ($Only.Count) { $targets = $targets | Where-Object { $Only -contains $_.name } }

$fwOut = Join-Path $root 'release\firmware'
$logs = Join-Path $root 'release\logs'
New-Item -ItemType Directory -Force $fwOut, $logs | Out-Null
$nrfutil = $env:SIFA_NRFUTIL
if (-not $nrfutil) { $nrfutil = 'D:\Agent\Apps\nordic\nrfutil.exe' }
$nrfutilHome = if ($env:SIFA_NRFUTIL_HOME) { $env:SIFA_NRFUTIL_HOME } else { 'D:\Agent\Apps\nordic\nrfutil-home' }  # 装了 nrf5sdk-tools 的 nrfutil 目录（NCS 工具链会把 NRFUTIL_HOME 指向自己的目录）

$summary = @()
foreach ($t in $targets) {
  $bdir = Join-Path $root ("build\" + $t.name)
  $log = Join-Path $logs ("build-" + $t.name + ".log")
  Write-Host "=== $($t.name): $($t.app) @ $($t.board)"
  $src = Join-Path $root ("firmware\" + $t.app)
  & west build -p always -b $t.board -d $bdir $src *> $log
  $rc = $LASTEXITCODE
  $warn = (Select-String -Path $log -Pattern 'warning:' -SimpleMatch | Measure-Object).Count
  if ($rc -ne 0) {
    Write-Host "    失败，见 $log" -ForegroundColor Red
    $summary += [pscustomobject]@{ target = $t.name; result = "FAIL($rc)"; warnings = $warn; file = '' }
    continue
  }
  $zdir = Join-Path $bdir ($t.app + '\zephyr')
  $dest = Join-Path $fwOut $t.out
  if ($t.out.EndsWith('.uf2')) {
    Copy-Item (Join-Path $zdir 'zephyr.uf2') $dest -Force
  } else {
    # Nordic open bootloader (dongle): app hex -> DFU zip, bootloader/MBR untouched
    $savedHome = $env:NRFUTIL_HOME
    $env:NRFUTIL_HOME = $nrfutilHome
    & $nrfutil nrf5sdk-tools pkg generate --hw-version 52 --sd-req 0x00 `
      --application (Join-Path $zdir 'zephyr.hex') --application-version 1 $dest *>> $log
    $prc = $LASTEXITCODE
    $env:NRFUTIL_HOME = $savedHome
    if ($prc -ne 0) { throw "nrfutil pkg generate 失败，见 $log" }
  }
  Copy-Item (Join-Path $zdir 'zephyr.hex') ($dest -replace '\.(uf2|zip)$', '.hex') -Force
  $summary += [pscustomobject]@{ target = $t.name; result = 'OK'; warnings = $warn; file = $t.out }
}

# checksums + build info for traceability
$info = Join-Path $fwOut 'BUILD-INFO.txt'
$ver = (Select-String -Path (Join-Path $root 'firmware\common\include\sifa\cp_payload.h') -Pattern 'SIFA_FW_(MAJOR|MINOR|PATCH) (\d+)' |
        ForEach-Object { $_.Matches[0].Groups[2].Value }) -join '.'
@("SIFA Wireless firmware $ver", "built $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz')", "NCS $((Split-Path $env:SIFA_NCS_DIR -Leaf))",
  "CP protocol v1, ESB link v1, config schema 1", "") | Set-Content $info -Encoding utf8
$summary | Format-Table -AutoSize | Out-String | Add-Content $info
Get-ChildItem $fwOut -File | Where-Object Name -ne 'BUILD-INFO.txt' | Where-Object Name -ne 'SHA256SUMS.txt' | ForEach-Object {
  "{0}  {1}" -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name
} | Set-Content (Join-Path $fwOut 'SHA256SUMS.txt') -Encoding ascii
$summary | Format-Table -AutoSize
if ($summary | Where-Object result -ne 'OK') { exit 1 }
