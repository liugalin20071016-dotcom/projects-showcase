$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$OutputEncoding = [Text.UTF8Encoding]::new($false)
$env:PYTHONUTF8 = '1'
$env:PYTHONIOENCODING = 'utf-8'
$HubRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))

function Import-HubEnv {
    $envFile = Join-Path $HubRoot '.env'
    if (Test-Path -LiteralPath $envFile) {
        foreach ($line in [IO.File]::ReadAllLines($envFile)) {
            if ($line.Trim() -match '^#|^$') { continue }
            if ($line -notmatch '^([A-Z][A-Z0-9_]*)=(.*)$') { throw 'Invalid .env entry; use KEY=value.' }
            $key = $Matches[1]
            $value = $Matches[2].Trim().Trim('"').Trim("'")
            if ($key -notmatch '^HUB_') { throw '.env only accepts HUB_ variables.' }
            # Runtime injection takes precedence over file placeholders.
            if (-not [Environment]::GetEnvironmentVariable($key, 'Process')) {
                [Environment]::SetEnvironmentVariable($key, $value, 'Process')
            }
        }
    }
    if (-not $env:HUB_PORT) { $env:HUB_PORT = '8787' }
    $portNumber = 0
    if (-not [int]::TryParse($env:HUB_PORT, [ref]$portNumber) -or $portNumber -lt 1024 -or $portNumber -gt 65535) {
        throw 'HUB_PORT must be 1024..65535.'
    }
    # Python loads DPAPI values inside its own process, never through script output.
    if (-not $env:HUB_AUTH_MODE -and -not (Test-Path -LiteralPath (Join-Path $HubRoot '.secrets\credentials.dpapi'))) {
        $env:HUB_AUTH_MODE = 'demo'
    }
    $script:HubUrl = "http://127.0.0.1:$env:HUB_PORT"
}

function Find-HubPython {
    $candidates = @()
    if ($env:HUB_PYTHON) { $candidates += $env:HUB_PYTHON }
    $candidates += (Join-Path $HubRoot '.venv\Scripts\python.exe')
    $command = Get-Command python -ErrorAction SilentlyContinue
    if ($command) { $candidates += $command.Source }
    $candidates += (Join-Path $env:USERPROFILE '.cache\codex-runtimes\codex-primary-runtime\dependencies\python\python.exe')
    foreach ($candidate in ($candidates | Select-Object -Unique)) {
        if (-not (Test-Path -LiteralPath $candidate)) { continue }
        try {
            & $candidate -c 'import sys, sqlite3; assert sys.version_info >= (3, 12)' 2>$null
            if ($LASTEXITCODE -eq 0) { return $candidate }
        } catch { continue }
    }
    throw 'Python 3.12+ was not found. Set HUB_PYTHON to a valid python.exe.'
}

function Get-HubHealth {
    try { return Invoke-RestMethod -Uri "$HubUrl/health" -TimeoutSec 3 -Proxy $null }
    catch { return $null }
}

function Test-HubProcess($state) {
    $processInfo = Get-CimInstance Win32_Process -Filter "ProcessId = $($state.pid)" -ErrorAction SilentlyContinue
    if (-not $processInfo) { return $false }
    $rootPattern = [regex]::Escape($HubRoot)
    $cmdLine = $processInfo.CommandLine
    if (-not $cmdLine -or $cmdLine -notmatch '-m hub\.server' -or $cmdLine -notmatch $rootPattern) { return $false }
    $process = Get-Process -Id $state.pid -ErrorAction SilentlyContinue
    if (-not $process) { return $false }
    return $process.StartTime.ToUniversalTime().ToString('o') -eq $state.started_at
}

Import-HubEnv
