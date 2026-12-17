# 编译随身扩音 release APK，可选直接装到 USB 连接的手机。
#   .\build.ps1            只编译，产物在 dist\
#   .\build.ps1 -Install   编译并 adb 安装
param([switch]$Install)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$tc = 'D:\Agent\claude\_toolchain'
$env:ANDROID_HOME = "$tc\android-sdk"
$env:GRADLE_USER_HOME = "$tc\gradle-home"
if (-not $env:JAVA_HOME) { $env:JAVA_HOME = 'C:\Program Files\Eclipse Adoptium\jdk-25.0.4.101-hotspot' }

& "$root\gradlew.bat" -p $root assembleRelease --console=plain
if ($LASTEXITCODE -ne 0) { throw "编译失败" }

$ver = (Select-String -Path "$root\app\build.gradle.kts" -Pattern 'versionName = "(.+)"').Matches[0].Groups[1].Value
New-Item -ItemType Directory -Force "$root\dist" | Out-Null
$apk = "$root\dist\随身扩音-$ver.apk"
Copy-Item "$root\app\build\outputs\apk\release\app-release.apk" $apk -Force
Write-Host "APK: $apk ($([math]::Round((Get-Item $apk).Length / 1KB)) KB)"

if ($Install) {
    & "$env:ANDROID_HOME\platform-tools\adb.exe" install -r $apk
}
