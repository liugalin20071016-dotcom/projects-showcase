. (Join-Path $PSScriptRoot 'Common.ps1')
$stateFile = Join-Path $HubRoot '.run\state.json'
if (-not (Test-Path -LiteralPath $stateFile)) { Write-Host 'No managed instance recorded.'; exit 0 }
$state = Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json
if ($state.root -ne $HubRoot) { throw 'State root mismatch; no process was changed.' }
if ($state.mode -eq 'docker') {
    Push-Location $HubRoot
    try {
        & docker compose stop
        if ($LASTEXITCODE -ne 0) { throw 'Docker stop failed.' }
    } finally { Pop-Location }
} elseif ($state.mode -eq 'native') {
    if (Test-HubProcess $state) {
        Stop-Process -Id $state.pid
        Wait-Process -Id $state.pid -Timeout 10 -ErrorAction SilentlyContinue
    } elseif (Get-Process -Id $state.pid -ErrorAction SilentlyContinue) {
        throw 'PID is not the recorded Hub process; refused to stop it.'
    }
} else { throw 'Invalid managed runtime mode.' }
$health = Get-HubHealth
if ($health -and $health.instance_id -eq $state.instance_id) { throw 'The managed service is still responding.' }
Write-Host 'Stopped. SQLite data and workspaces are retained.'
