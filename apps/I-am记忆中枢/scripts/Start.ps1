param([ValidateSet('auto','docker','native')][string]$Mode = 'auto')
. (Join-Path $PSScriptRoot 'Common.ps1')

New-Item -ItemType Directory -Path (Join-Path $HubRoot '.run'),(Join-Path $HubRoot 'logs') -Force | Out-Null
$existing = Get-HubHealth
if ($existing) {
    $stateFile = Join-Path $HubRoot '.run\state.json'
    if (Test-Path -LiteralPath $stateFile) {
        $state = Get-Content -LiteralPath $stateFile -Raw | ConvertFrom-Json
        if ($existing.service -eq 'personal-ai-hub' -and $existing.instance_id -eq $state.instance_id) {
            Write-Host "Already running: $HubUrl ($($state.mode))"
            exit 0
        }
    }
    throw "Port $env:HUB_PORT is used by another service or unmanaged instance. No process was changed."
}
$dockerReady = $false
if ($Mode -ne 'native' -and (Get-Command docker -ErrorAction SilentlyContinue)) {
    try {
        & docker info --format '{{.ServerVersion}}' 2>$null | Out-Null
        if ($LASTEXITCODE -eq 0) {
            & docker compose version 2>$null | Out-Null
            $dockerReady = $LASTEXITCODE -eq 0
        }
    } catch { $dockerReady = $false }
}
if ($Mode -eq 'docker' -and -not $dockerReady) { throw 'Docker Desktop / Compose is not available.' }
if (Test-Path -LiteralPath (Join-Path $HubRoot '.secrets\credentials.dpapi')) {
    if ($Mode -eq 'auto') { $dockerReady = $false }
    if ($Mode -eq 'docker' -and ($env:HUB_AUTH_MODE -ne 'env' -or -not $env:HUB_TOKEN_CODEX -or -not $env:HUB_TOKEN_CLAUDE -or -not $env:HUB_TOKEN_REVIEWER -or -not $env:HUB_TOKEN_OWNER)) {
        throw 'Protected Windows credentials use native mode. Docker requires explicit runtime injection of all four credentials; demo downgrade is refused.'
    }
}
if ($dockerReady) {
    Push-Location $HubRoot
    try {
        & docker compose up -d --build
        if ($LASTEXITCODE -ne 0) { throw 'Docker Compose startup failed. Inspect docker compose logs.' }
    } finally { Pop-Location }
    $state = @{mode='docker'; root=$HubRoot; instance_id=$null}
} else {
    $oldStateFile = Join-Path $HubRoot '.run\state.json'
    if (Test-Path -LiteralPath $oldStateFile) {
        $oldState = Get-Content -LiteralPath $oldStateFile -Raw | ConvertFrom-Json
        if ($oldState.mode -eq 'native' -and (Test-HubProcess $oldState)) {
            throw 'Existing Hub process is not healthy. Inspect logs or run Stop.ps1 before retrying.'
        }
    }
    $python = Find-HubPython
    $process = Start-Process -FilePath $python -ArgumentList @('-m','hub.server','--root',('"' + $HubRoot + '"')) -WorkingDirectory $HubRoot -WindowStyle Hidden -PassThru -RedirectStandardOutput (Join-Path $HubRoot 'logs\native.stdout.log') -RedirectStandardError (Join-Path $HubRoot 'logs\native.stderr.log')
    $state = @{mode='native'; root=$HubRoot; pid=$process.Id; started_at=$process.StartTime.ToUniversalTime().ToString('o'); instance_id=$null; python=$python}
}
$state | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $HubRoot '.run\state.json') -Encoding utf8
for ($attempt=0; $attempt -lt 30; $attempt++) {
    $health = Get-HubHealth
    if ($health -and $health.service -eq 'personal-ai-hub') {
        $state.instance_id = $health.instance_id
        $state | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $HubRoot '.run\state.json') -Encoding utf8
        Write-Host "Started: $HubUrl ($($state.mode)); memory=$($health.memory_backend); auth=$($health.auth_mode)"
        if ($health.auth_mode -eq 'demo') { Write-Host 'Demo credentials are public placeholders. Use only synthetic data until env authentication is configured.' }
        exit 0
    }
    if ($state.mode -eq 'native' -and -not (Get-Process -Id $state.pid -ErrorAction SilentlyContinue)) { break }
    Start-Sleep -Milliseconds 500
}
throw 'Startup did not pass health verification. Inspect logs/native.stderr.log or docker compose logs.'
