. (Join-Path $PSScriptRoot 'Common.ps1')
$python = Find-HubPython
Push-Location $HubRoot
try {
    & $python -m hub.maintenance backup --root $HubRoot
    if ($LASTEXITCODE -ne 0) { throw 'Backup failed.' }
} finally { Pop-Location }
