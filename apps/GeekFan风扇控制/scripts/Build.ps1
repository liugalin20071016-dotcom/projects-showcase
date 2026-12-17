<#
  Builds, tests and publishes GeekFan into dist\GeekFan (framework-dependent, needs the .NET 10 runtime).
#>
param(
    [string]$Output = (Join-Path $PSScriptRoot '..\dist\GeekFan')
)

$ErrorActionPreference = 'Stop'
$src = Join-Path $PSScriptRoot '..\src'

dotnet test (Join-Path $src 'GeekFan.Tests\GeekFan.Tests.csproj') -c Release
if ($LASTEXITCODE -ne 0) { throw "测试失败，已停止发布。" }

if (Test-Path $Output) { Remove-Item $Output -Recurse -Force }
foreach ($project in 'GeekFan.Service', 'GeekFan.App') {
    dotnet publish (Join-Path $src "$project\$project.csproj") -c Release -o $Output --nologo
    if ($LASTEXITCODE -ne 0) { throw "$project 发布失败。" }
}

# Load the sensor library through the real service host, exactly as the installed service will.
$check = & (Join-Path $Output 'GeekFan.Service.exe') --check-sensors
Write-Output "传感器库检查：$check"
if ($LASTEXITCODE -ne 0) { throw "发布目录里的传感器库无法初始化，已停止发布。" }

Copy-Item (Join-Path $PSScriptRoot '..\lib\LICENSE') (Join-Path $Output 'LICENSE-MPL-2.0.txt') -Force
Get-ChildItem $Output -Filter *.pdb | Remove-Item -Force
Write-Output "已发布到 $((Resolve-Path $Output).Path)"
