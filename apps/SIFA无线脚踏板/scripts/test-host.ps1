# 在 PC 上编译并运行固件公共逻辑的单元测试与链路模拟（不需要硬件），并重新生成
# protocol/test-vectors.json（网页配置器的测试用它核对与固件完全一致的字节）。
# 编译器：Zig 自带的 clang（zig cc）。默认找 D:\Agent\Apps\zig-*；其它位置请设 $env:SIFA_ZIG。
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$zig = $env:SIFA_ZIG
if (-not $zig) { $zig = (Get-ChildItem 'D:\Agent\Apps\zig-*\zig.exe' -ErrorAction SilentlyContinue | Select-Object -First 1).FullName }
if (-not $zig) { $zig = (Get-Command zig -ErrorAction SilentlyContinue).Source }
if (-not $zig) { throw '找不到 zig.exe：从 https://ziglang.org/download/ 下载解压后设置 $env:SIFA_ZIG' }
$out = Join-Path $root 'release\logs'
New-Item -ItemType Directory -Force $out | Out-Null
$common = @(Get-ChildItem (Join-Path $root 'firmware\common\src\*.c')) | ForEach-Object FullName
$flags = @('-std=c11', '-O1', '-g', '-Wall', '-Wextra', '-Werror', '-Wno-unused-parameter',
           '-fsanitize=undefined', '-fno-sanitize-trap=undefined',
           '-I', (Join-Path $root 'firmware\common\include'), '-I', (Join-Path $root 'tests\host'))

# 1) tests
$tests = @(Get-ChildItem (Join-Path $root 'tests\host\*.c') | Where-Object Name -ne 'gen_vectors.c') | ForEach-Object FullName
$exe = Join-Path $out 'sifa_host_tests.exe'
& $zig cc @flags @common @tests -o $exe
if ($LASTEXITCODE -ne 0) { throw "测试编译失败 ($LASTEXITCODE)" }
& $exe
$rc = $LASTEXITCODE

# 2) test vectors (needs a real-crypto-free subset only: config, cp, util)
$gen = Join-Path $out 'sifa_gen_vectors.exe'
$vsrc = @('util.c', 'hid.c', 'config.c', 'cp.c') | ForEach-Object { Join-Path $root "firmware\common\src\$_" }
& $zig cc @flags @vsrc (Join-Path $root 'tests\host\gen_vectors.c') -o $gen
if ($LASTEXITCODE -ne 0) { throw "向量生成器编译失败 ($LASTEXITCODE)" }
& $gen (Join-Path $root 'protocol\test-vectors.json')
if ($LASTEXITCODE -ne 0) { throw '生成测试向量失败' }
exit $rc
