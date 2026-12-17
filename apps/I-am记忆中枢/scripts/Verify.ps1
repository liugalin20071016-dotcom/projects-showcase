param([switch]$ReadBack)
. (Join-Path $PSScriptRoot 'Common.ps1')
$python = Find-HubPython
Push-Location $HubRoot
try {
    if ($ReadBack) { & $python -m tests.acceptance --base-url $HubUrl --read-back }
    else { & $python -m tests.acceptance --base-url $HubUrl }
    if ($LASTEXITCODE -ne 0) { throw 'Acceptance verification failed.' }
} finally { Pop-Location }
