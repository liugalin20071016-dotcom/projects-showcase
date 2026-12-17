# SIFA Wireless - 载入 nRF Connect SDK 构建环境（在 PowerShell 里用点号执行：. .\scripts\env.ps1）
# 默认找 D:\Agent\Apps\ncs；装在别处就先设 $env:SIFA_NCS_ROOT（sdk-manager 的 --install-dir）。
param([string]$NcsRoot = $(if ($env:SIFA_NCS_ROOT) { $env:SIFA_NCS_ROOT } else { 'D:\Agent\Apps\ncs' }),
      [string]$NcsVersion = 'v3.4.3')

$ErrorActionPreference = 'Stop'
$index = Join-Path $NcsRoot 'toolchains\toolchains.json'
if (-not (Test-Path $index)) { throw "找不到 $index 。请先按 docs/02-构建与烧录.md 安装 NCS $NcsVersion。" }
$entry = (Get-Content $index -Raw | ConvertFrom-Json)[0].toolchains | Where-Object { $_.ncs_versions -contains $NcsVersion } | Select-Object -First 1
if (-not $entry) { throw "toolchains.json 里没有 $NcsVersion 对应的工具链" }
$tc = Join-Path $NcsRoot ("toolchains\" + $entry.identifier.bundle_id)
$envDef = Get-Content (Join-Path $tc 'environment.json') -Raw | ConvertFrom-Json
foreach ($v in $envDef.env_vars) {
    if ($v.type -eq 'relative_paths') {
        $vals = ($v.values | ForEach-Object { Join-Path $tc $_ }) -join ';'
        if ($v.existing_value_treatment -eq 'prepend_to' -and [Environment]::GetEnvironmentVariable($v.key, 'Process')) {
            $vals = $vals + ';' + [Environment]::GetEnvironmentVariable($v.key, 'Process')
        }
        [Environment]::SetEnvironmentVariable($v.key, $vals, 'Process')
    } elseif ($v.type -eq 'string') {
        [Environment]::SetEnvironmentVariable($v.key, $v.value, 'Process')
    }
}
$env:ZEPHYR_BASE = Join-Path $NcsRoot "$NcsVersion\zephyr"
$env:SIFA_NCS_DIR = Join-Path $NcsRoot $NcsVersion
Write-Host "NCS $NcsVersion  工具链 $tc"
