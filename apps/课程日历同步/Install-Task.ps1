# 注册 Windows 计划任务：登录后每 30 分钟同步一次（无窗口），只对当前用户生效。
# 卸载：Unregister-ScheduledTask -TaskName CalSync-Google-QQ -Confirm:$false
param([int]$Minutes = 30)

$py = if ($env:CALSYNC_PYTHON) { $env:CALSYNC_PYTHON } else {
    "C:\Users\<user>\.cache\codex-runtimes\codex-primary-runtime\dependencies\python\python.exe" }
$pyw = Join-Path (Split-Path $py) "pythonw.exe"
if (-not (Test-Path $pyw)) { throw "找不到 $pyw" }
$script = Join-Path $PSScriptRoot "calsync.py"

$action = New-ScheduledTaskAction -Execute $pyw -Argument "-I `"$script`" sync" -WorkingDirectory $PSScriptRoot
# 两个触发器：登录时开始重复（重启后），以及从现在开始重复（注册后当次开机就生效）
$logon = New-ScheduledTaskTrigger -AtLogOn -User $env:USERNAME
$logon.Repetition = (New-ScheduledTaskTrigger -Once -At (Get-Date) `
    -RepetitionInterval (New-TimeSpan -Minutes $Minutes)).Repetition
$now = New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(1) `
    -RepetitionInterval (New-TimeSpan -Minutes $Minutes)
$trigger = @($logon, $now)
$settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -AllowStartIfOnBatteries `
    -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 5) -MultipleInstances IgnoreNew

Register-ScheduledTask -TaskName "CalSync-Google-QQ" -Action $action -Trigger $trigger -Settings $settings `
    -Description "Google 课程日历 → QQ 邮箱 CalDAV 单向同步（D:\Agent\claude\calendar-sync）" -Force | Out-Null
Write-Host "已注册计划任务 CalSync-Google-QQ：登录后每 $Minutes 分钟同步一次。日志：logs\sync.log"
