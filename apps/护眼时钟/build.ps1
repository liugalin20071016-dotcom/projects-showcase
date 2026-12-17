# 用 Windows 自带的 .NET 3.5 编译器构建（Win7 系统自带 .NET 3.5，无需安装任何东西）
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = "$env:WINDIR\Microsoft.NET\Framework\v3.5\csc.exe"
$out = Join-Path $root 'dist'
$tmp = Join-Path $root 'build'
New-Item -ItemType Directory -Force $out, $tmp | Out-Null
$src = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName }
$common = @('/nologo', '/codepage:65001', '/target:winexe', '/platform:anycpu', '/optimize+',
            '/r:System.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll',
            "/win32manifest:$(Join-Path $root 'src\app.manifest')")

# 第一次编译：只为了导出图标
& $csc @common "/out:$tmp\icon-tool.exe" @src
if ($LASTEXITCODE) { throw 'compile 1 failed' }
& "$tmp\icon-tool.exe" --export-icon "$tmp\icon.ico" | Out-Null
Start-Sleep -Milliseconds 300

# 正式编译：带上图标
$exe = Join-Path $out '护眼时钟.exe'
& $csc @common "/win32icon:$tmp\icon.ico" "/out:$exe" @src
if ($LASTEXITCODE) { throw 'compile 2 failed' }

# 可选的配置文件：让没装 .NET 3.5 的 Win10/11 也能用 .NET 4 运行（Win7 用不到）
@'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <startup>
    <supportedRuntime version="v2.0.50727"/>
    <supportedRuntime version="v4.0"/>
  </startup>
</configuration>
'@ | Set-Content -Encoding UTF8 "$exe.config"

Get-Item $exe | Select-Object Name, Length
