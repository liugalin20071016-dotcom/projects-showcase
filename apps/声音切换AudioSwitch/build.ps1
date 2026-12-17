# 编译声音切换 → bin\AudioSwitch.exe
# 用 .NET SDK 自带的 Roslyn 编译器，直接引用 Windows 自带的 .NET Framework 4.8 程序集：
# 不用 NuGet、不下载任何包；生成的 exe 只依赖系统自带的 .NET Framework。
# 正在运行的旧版本会先被通知退出（--quit），编译完用 -Run 直接启动新版本。
param([switch]$Run)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'

$sdkLine = (& dotnet --list-sdks) | Select-Object -Last 1
if ($sdkLine -notmatch '^(\S+) \[(.+)\]$') { throw "找不到 .NET SDK（dotnet --list-sdks 无输出）" }
$csc = Join-Path $Matches[2] "$($Matches[1])\Roslyn\bincore\csc.dll"
if (-not (Test-Path $csc)) { throw "找不到编译器 $csc" }

$out = Join-Path $root 'bin'
$exe = Join-Path $out 'AudioSwitch.exe'
New-Item -ItemType Directory -Force $out | Out-Null

# 先让运行中的旧版本退出，exe 才能覆盖
if (Test-Path $exe) {
    & $exe --quit
    $deadline = (Get-Date).AddSeconds(3)
    while ((Get-Process AudioSwitch -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 100 }
}

$refs = 'mscorlib', 'System', 'System.Core', 'System.Xaml', 'System.Web.Extensions',
        'System.Windows.Forms', 'System.Drawing',
        'WPF\WindowsBase', 'WPF\PresentationCore', 'WPF\PresentationFramework' |
        ForEach-Object { "-r:$fw\$_.dll" }
$src = Get-ChildItem (Join-Path $root 'src') -Recurse -Filter *.cs | ForEach-Object FullName

$cscArgs = @($csc, '-nologo', '-langversion:latest', '-nullable:enable', '-nostdlib', '-noconfig', '-codepage:65001', '-utf8output',
             '-target:winexe', '-optimize+', '-warn:4', "-out:$exe", "-win32manifest:$root\app.manifest")
if (-not (Test-Path "$root\assets\AudioSwitch.ico")) { & "$root\assets\make-icon.ps1" }
$cscArgs += "-win32icon:$root\assets\AudioSwitch.ico"
$cscArgs += $refs + $src
$output = & dotnet @cscArgs 2>&1
$output | ForEach-Object { Write-Host $_ }
if ($LASTEXITCODE -ne 0) { throw "编译失败（退出码 $LASTEXITCODE）" }

Get-ChildItem $out -Filter '*_AudioSwitch.exe' -ErrorAction SilentlyContinue | ForEach-Object { try { Remove-Item $_.FullName -ErrorAction Stop } catch { } }
Write-Host "已生成 $exe"
if ($Run) { Start-Process $exe }
