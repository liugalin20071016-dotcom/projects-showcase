. (Join-Path $PSScriptRoot 'Common.ps1')
$health = Get-HubHealth
if (-not $health -or $health.service -ne 'personal-ai-hub' -or $health.status -ne 'ok') { throw 'Hub is not healthy.' }
$health | ConvertTo-Json -Depth 5
