# 打包成一个轻量 exe（约 1.6 MB）：单文件 + 依赖系统已装的 .NET 10 桌面运行时和 WebView2 运行时
# 输出到 单文件\TSW路书.exe。不含线路数据（数据由使用者自备，不随程序分发）。
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$out = "$root\单文件"
Remove-Item "$out\TSW路书.exe", "$out\TswEbula.exe" -Force -ErrorAction SilentlyContinue   # 只删旧 exe，保留旁边的 settings.json / WebView2 缓存
dotnet publish "$root\src\TswEbula" -c Release -nologo -v q -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none `
  -p:AllowedReferenceRelatedFileExtensions=none -o $out
Rename-Item "$out\TswEbula.exe" "TSW路书.exe"
Write-Host "已打包：$out\TSW路书.exe"
