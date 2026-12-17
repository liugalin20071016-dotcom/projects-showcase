. (Join-Path $PSScriptRoot 'Common.ps1')
$health = Get-HubHealth
if (-not $health) {
    & (Join-Path $HubRoot 'Start.cmd')
    if ($LASTEXITCODE -ne 0) { throw 'Hub startup failed.' }
}
$python = Find-HubPython
Push-Location $HubRoot
try {
    & $python -m hub.open_manager --root $HubRoot --base-url $HubUrl
    if ($LASTEXITCODE -ne 0) { throw 'Memory manager sign-in failed.' }
} finally { Pop-Location }
