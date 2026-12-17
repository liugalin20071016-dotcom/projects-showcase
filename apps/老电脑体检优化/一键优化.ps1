# 一键优化（给妈妈的老电脑用）
# 双击同目录的「一键优化.cmd」运行。会先列出要改的东西，确认后才执行；
# 改之前会备份，再运行一次选「还原」就能全部改回去。不卸载软件、不删除文件。
#
# 做的事：
#   1. 关掉桌宠，并禁用它的开机自启（桌宠在这台电脑上占了约 69% CPU）
#   2. 禁用这些开机自启：夸克浏览器、夸克更新程序、360 画报、百度网盘检测
#      （用的是和任务管理器「启动」页「禁用」完全一样的方式，以后在任务管理器里可以重新启用）
#   3. 关掉微信输入法的自动更新程序（它在后台开了一堆网页内核进程）
#   4. 虚拟内存改为「系统自动管理」（原来只有 1.5 GB，内存一紧就容易卡死/闪退；重启后生效）
#   5. 把护眼时钟从微信「接收文件」文件夹挪到 D:\护眼时钟（微信清理缓存时会把它删掉）
#   6. 清除捆绑软件残留 DesktopRestTray（QYDesktopRest）：结束进程、删开机自启、禁用相关计划任务、
#      文件夹移到回收站（不是永久删除）
#
# 参数（一般用不到）：-DryRun 只演练不修改；-Yes 不询问直接执行优化
param([switch]$DryRun, [switch]$Yes, [switch]$Undo)
$ErrorActionPreference = 'Stop'

# ---------- 需要管理员权限（改虚拟内存要用） ----------
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin -and -not $DryRun) {
    Write-Host '需要管理员权限，正在请求……（请在弹出的窗口点「是」）' -ForegroundColor Yellow
    $a = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    if ($Yes) { $a += '-Yes' }
    if ($Undo) { $a += '-Undo' }
    Start-Process powershell.exe -Verb RunAs -ArgumentList $a
    exit
}

$BackupDir = Join-Path $env:ProgramData '电脑优化备份'
$BackupFile = Join-Path $BackupDir 'backup.json'
$LogFile = Join-Path $BackupDir ('日志_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.txt')
$ApprovedKeys = @{
    'HKCU' = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run'
    'HKLM' = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run'
}
$RunKeys = @{
    'HKCU' = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    'HKLM' = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run'
}
# 要禁用的开机自启（按名称匹配）
$StartupTargets = @(
    @{ Pattern = '^ClaudePet$';             Label = '桌宠 ClaudePet' },
    @{ Pattern = '^quark$';                 Label = '夸克浏览器' },
    @{ Pattern = '^QuarkUpdaterTask';       Label = '夸克更新程序' },
    @{ Pattern = '^360huabao$';             Label = '360 画报（推送壁纸广告）' },
    @{ Pattern = '^BaiduYunDetect$';        Label = '百度网盘检测' }
)
$EyeDir = 'D:\护眼时钟'
if (-not (Test-Path 'D:\')) { $EyeDir = 'C:\护眼时钟' }

$log = New-Object System.Collections.Generic.List[string]
function Say([string]$s, [string]$color = 'Gray') { Write-Host $s -ForegroundColor $color; $log.Add($s) }
function Ok([string]$s) { Say ('  ✓ ' + $s) 'Green' }
function Skip([string]$s) { Say ('  - ' + $s) 'DarkGray' }
function Bad([string]$s) { Say ('  ✗ ' + $s) 'Red' }
function SaveLog {
    if ($DryRun) { return }
    New-Item -ItemType Directory -Force $BackupDir | Out-Null
    $log | Out-File $LogFile -Encoding utf8
}
function Pause-End {
    Write-Host ''
    if ($Host.Name -eq 'ConsoleHost' -and -not $Yes) { try { Read-Host '按回车关闭' | Out-Null } catch { } }
}

# 任务管理器「启动」页的禁用方式：StartupApproved 里写 03 开头的 12 字节
function Disabled-Bytes {
    $ft = [BitConverter]::GetBytes([DateTime]::Now.ToFileTime())
    return [byte[]](@(3, 0, 0, 0) + $ft)
}

function Find-StartupItems {
    $found = @()
    foreach ($hive in 'HKCU', 'HKLM') {
        $run = Get-ItemProperty -Path $RunKeys[$hive] -ErrorAction SilentlyContinue
        if (-not $run) { continue }
        foreach ($p in $run.PSObject.Properties) {
            if ($p.Name -like 'PS*') { continue }
            foreach ($t in $StartupTargets) {
                if ($p.Name -match $t.Pattern) {
                    $found += [pscustomobject]@{ Hive = $hive; Name = $p.Name; Label = $t.Label; Command = '' + $p.Value }
                }
            }
        }
    }
    return $found
}

function Is-Disabled($hive, $name) {
    $v = (Get-ItemProperty -Path $ApprovedKeys[$hive] -Name $name -ErrorAction SilentlyContinue).$name
    return ($v -and $v.Length -ge 1 -and ($v[0] -band 1) -eq 1)
}

# 捆绑软件残留：DesktopRestTray（QYDesktopRest）
$JunkPattern = 'QYDesktopRest|DesktopRestTray'
function Find-Junk {
    $r = [ordered]@{ RunValues = @(); Procs = @(); Folders = @(); Tasks = @() }
    foreach ($hive in 'HKCU', 'HKLM') {
        $run = Get-ItemProperty -Path $RunKeys[$hive] -ErrorAction SilentlyContinue
        if (-not $run) { continue }
        foreach ($p in $run.PSObject.Properties) {
            if ($p.Name -like 'PS*') { continue }
            if ($p.Name -match $JunkPattern -or ('' + $p.Value) -match $JunkPattern) {
                $r.RunValues += [pscustomobject]@{ Hive = $hive; Name = $p.Name; Value = '' + $p.Value }
            }
        }
    }
    $r.Procs = @(Get-Process -ErrorAction SilentlyContinue | Where-Object { $_.ProcessName -match $JunkPattern -or ('' + $_.Path) -match $JunkPattern })
    $dirs = @((Join-Path $env:APPDATA 'QYDesktopRest'), (Join-Path $env:LOCALAPPDATA 'QYDesktopRest'))
    foreach ($v in $r.RunValues) {
        if ($v.Value -match '^"?([^"]+\.exe)') { $dirs += (Split-Path $matches[1] -Parent) }
    }
    $r.Folders = @($dirs | Where-Object { $_ -match $JunkPattern -and (Test-Path $_) } | Select-Object -Unique)
    $r.Tasks = @(Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object {
        $_.State -ne 'Disabled' -and (($_.Actions | ForEach-Object { '' + $_.Execute + ' ' + $_.Arguments }) -join ' ') -match $JunkPattern })
    return $r
}

function Find-EyeClock {
    $path = $null
    $run = (Get-ItemProperty -Path $RunKeys['HKCU'] -Name '护眼时钟' -ErrorAction SilentlyContinue).'护眼时钟'
    if ($run -and $run -match '^"([^"]+)"') { $path = $matches[1] }
    $proc = Get-Process -Name '护眼时钟' -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $path -and $proc) { $path = $proc.Path }
    return $path
}

# =====================================================================
#                                还原
# =====================================================================
function Do-Undo {
    if (-not (Test-Path $BackupFile)) { Say '没有找到备份，之前没有用这个脚本优化过。' 'Yellow'; return }
    $b = Get-Content $BackupFile -Raw -Encoding UTF8 | ConvertFrom-Json
    Say ('找到 ' + $b.Time + ' 的优化备份，开始还原……') 'Cyan'
    foreach ($s in $b.Startup) {
        $key = $ApprovedKeys[$s.Hive]
        try {
            if ($s.Before) {
                Set-ItemProperty -Path $key -Name $s.Name -Value ([byte[]]([Convert]::FromBase64String($s.Before))) -Type Binary
            } else {
                Remove-ItemProperty -Path $key -Name $s.Name -ErrorAction SilentlyContinue
            }
            Ok ('开机自启已恢复：' + $s.Label)
        } catch { Bad ('恢复失败：' + $s.Label + '  ' + $_.Exception.Message) }
    }
    if ($b.Pagefile -and $b.Pagefile.Changed) {
        try {
            $cs = Get-WmiObject Win32_ComputerSystem -EnableAllPrivileges
            $cs.AutomaticManagedPagefile = [bool]$b.Pagefile.Automatic
            $cs.Put() | Out-Null
            foreach ($pf in $b.Pagefile.Settings) {
                $cur = Get-WmiObject Win32_PageFileSetting | Where-Object { $_.Name -eq $pf.Name }
                if ($cur) { $cur.InitialSize = [uint32]$pf.InitialSize; $cur.MaximumSize = [uint32]$pf.MaximumSize; $cur.Put() | Out-Null }
                else { Set-WmiInstance -Class Win32_PageFileSetting -Arguments @{ Name = $pf.Name; InitialSize = [uint32]$pf.InitialSize; MaximumSize = [uint32]$pf.MaximumSize } | Out-Null }
            }
            Ok '虚拟内存设置已恢复（重启后生效）'
        } catch { Bad ('虚拟内存恢复失败：' + $_.Exception.Message) }
    }
    foreach ($s in @($b.RemovedRun)) {
        if (-not $s) { continue }
        try { Set-ItemProperty -Path $RunKeys[$s.Hive] -Name $s.Name -Value $s.Value; Ok ('开机自启已加回：' + $s.Name) }
        catch { Bad ('加回失败：' + $s.Name + '  ' + $_.Exception.Message) }
    }
    foreach ($s in @($b.DisabledTasks)) {
        if (-not $s) { continue }
        try { Enable-ScheduledTask -TaskPath $s.TaskPath -TaskName $s.TaskName | Out-Null; Ok ('计划任务已重新启用：' + $s.TaskName) }
        catch { Bad ('启用失败：' + $s.TaskName + '  ' + $_.Exception.Message) }
    }
    foreach ($d in @($b.RecycledFolders)) { if ($d) { Skip ('移到回收站的文件夹需要手动从回收站还原：' + $d) } }
    Skip '桌宠、微信输入法更新程序不会自动重新打开；护眼时钟留在新位置（不影响使用）'
    Rename-Item $BackupFile ('backup_已还原_' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.json')
    Say '还原完成。' 'Cyan'
}

# =====================================================================
#                                优化
# =====================================================================
function Do-Optimize {
    $items = Find-StartupItems
    $eye = Find-EyeClock
    $eyeNeedsMove = $eye -and ($eye -match '\\xwechat_files\\|\\WeChat Files\\|\\msg\\file\\' -or -not (Test-Path $eye))
    $cs = Get-WmiObject Win32_ComputerSystem
    $pfAuto = [bool]$cs.AutomaticManagedPagefile
    $pfSettings = @(Get-WmiObject Win32_PageFileSetting | ForEach-Object { @{ Name = $_.Name; InitialSize = $_.InitialSize; MaximumSize = $_.MaximumSize } })
    $pet = Get-Process -Name 'ClaudePet' -ErrorAction SilentlyContinue
    $wetype = Get-Process -Name 'wetype_update' -ErrorAction SilentlyContinue
    $junk = Find-Junk
    $hasJunk = ($junk.RunValues.Count + $junk.Procs.Count + $junk.Folders.Count + $junk.Tasks.Count) -gt 0

    Say '将要做这些事：' 'Cyan'
    $n = 0
    if ($pet) { $n++; Say ("  {0}. 关闭正在运行的桌宠" -f $n) }
    foreach ($i in $items) {
        $n++
        $state = ''
        if (Is-Disabled $i.Hive $i.Name) { $state = '（已经是禁用的，跳过）' }
        Say ("  {0}. 禁用开机自启：{1} {2}" -f $n, $i.Label, $state)
    }
    if ($wetype) { $n++; Say ("  {0}. 关闭微信输入法的自动更新程序" -f $n) }
    if (-not $pfAuto) { $n++; Say ("  {0}. 虚拟内存改为系统自动管理（现在：{1}）" -f $n, (($pfSettings | ForEach-Object { '{0} {1}~{2} MB' -f $_.Name, $_.InitialSize, $_.MaximumSize }) -join '，')) }
    if ($eyeNeedsMove) { $n++; Say ("  {0}. 护眼时钟挪到 {1}（现在在：{2}）" -f $n, $EyeDir, $eye) }
    if ($hasJunk) {
        $n++; Say ("  {0}. 清除捆绑软件残留 DesktopRestTray（QYDesktopRest）：" -f $n)
        if ($junk.Procs.Count) { Say ('       结束进程：' + (($junk.Procs | ForEach-Object { $_.ProcessName }) -join '，')) }
        foreach ($v in $junk.RunValues) { Say ('       删除开机自启：' + $v.Name) }
        foreach ($t in $junk.Tasks) { Say ('       禁用计划任务：' + $t.TaskPath + $t.TaskName) }
        foreach ($d in $junk.Folders) { Say ('       文件夹移到回收站：' + $d) }
    }
    if ($n -eq 0) { Say '  没有需要优化的项目。' 'Green'; return }
    Say '  （夸克、WPS 如果正开着不会被关掉，不影响正在用的东西）' 'DarkGray'

    if ($DryRun) { Say ''; Say '演练模式：只列出，不做任何修改。' 'Yellow'; return }
    if (-not $Yes) {
        Write-Host ''
        $ans = Read-Host '确认执行吗？输入 Y 回车执行，直接回车取消'
        if ($ans -notmatch '^[Yy]') { Say '已取消，没有做任何修改。' 'Yellow'; return }
    }

    # ---- 先备份（已有备份就合并：最早的原始状态永远保留，不会被第二次运行覆盖） ----
    New-Item -ItemType Directory -Force $BackupDir | Out-Null
    $old = $null
    if (Test-Path $BackupFile) { $old = Get-Content $BackupFile -Raw -Encoding UTF8 | ConvertFrom-Json }
    $backup = [ordered]@{ Time = (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'); Startup = @(); Pagefile = @{ Changed = $false; Automatic = $pfAuto; Settings = $pfSettings }; RemovedRun = @(); DisabledTasks = @(); RecycledFolders = @() }
    if ($old) {
        $backup.Time = $old.Time
        foreach ($s in $old.Startup) { $backup.Startup += @{ Hive = $s.Hive; Name = $s.Name; Label = $s.Label; Before = $s.Before } }
        foreach ($s in @($old.RemovedRun)) { if ($s) { $backup.RemovedRun += @{ Hive = $s.Hive; Name = $s.Name; Value = $s.Value } } }
        foreach ($s in @($old.DisabledTasks)) { if ($s) { $backup.DisabledTasks += @{ TaskPath = $s.TaskPath; TaskName = $s.TaskName } } }
        foreach ($s in @($old.RecycledFolders)) { if ($s) { $backup.RecycledFolders += '' + $s } }
        if ($old.Pagefile -and $old.Pagefile.Changed) {
            $backup.Pagefile = @{ Changed = $true; Automatic = [bool]$old.Pagefile.Automatic; Settings = @($old.Pagefile.Settings | ForEach-Object { @{ Name = $_.Name; InitialSize = $_.InitialSize; MaximumSize = $_.MaximumSize } }) }
        }
    }
    foreach ($i in $items) {
        if ($backup.Startup | Where-Object { $_.Hive -eq $i.Hive -and $_.Name -eq $i.Name }) { continue }
        $before = (Get-ItemProperty -Path $ApprovedKeys[$i.Hive] -Name $i.Name -ErrorAction SilentlyContinue).($i.Name)
        $b64 = $null
        if ($before) { $b64 = [Convert]::ToBase64String([byte[]]$before) }
        $backup.Startup += @{ Hive = $i.Hive; Name = $i.Name; Label = $i.Label; Before = $b64 }
    }
    $backup | ConvertTo-Json -Depth 5 | Out-File $BackupFile -Encoding utf8
    Say ''
    Say ('已备份原来的设置到：' + $BackupFile) 'DarkGray'
    Say ''

    # ---- 1. 关桌宠 ----
    if ($pet) {
        try { $pet | Stop-Process -Force; Ok '桌宠已关闭' } catch { Bad ('关闭桌宠失败：' + $_.Exception.Message) }
    }

    # ---- 2. 禁用开机自启 ----
    foreach ($i in $items) {
        if (Is-Disabled $i.Hive $i.Name) { Skip ($i.Label + ' 本来就是禁用的'); continue }
        try {
            $key = $ApprovedKeys[$i.Hive]
            if (-not (Test-Path $key)) { New-Item -Path $key -Force | Out-Null }
            Set-ItemProperty -Path $key -Name $i.Name -Value (Disabled-Bytes) -Type Binary
            Ok ('已禁用开机自启：' + $i.Label)
        } catch { Bad ('禁用失败：' + $i.Label + '  ' + $_.Exception.Message) }
    }

    # ---- 3. 微信输入法更新程序 ----
    if ($wetype) {
        try { $wetype | Stop-Process -Force; Ok '微信输入法的自动更新程序已关闭（输入法本身照常能用）' } catch { Bad ('关闭失败：' + $_.Exception.Message) }
    }

    # ---- 4. 虚拟内存 ----
    if (-not $pfAuto) {
        try {
            $cs2 = Get-WmiObject Win32_ComputerSystem -EnableAllPrivileges
            $cs2.AutomaticManagedPagefile = $true
            $cs2.Put() | Out-Null
            $backup.Pagefile.Changed = $true
            $backup | ConvertTo-Json -Depth 5 | Out-File $BackupFile -Encoding utf8
            Ok '虚拟内存已改为系统自动管理（重启电脑后生效）'
        } catch { Bad ('虚拟内存设置失败：' + $_.Exception.Message) }
    }

    # ---- 5. 护眼时钟搬家 ----
    if ($eyeNeedsMove) {
        try {
            if (-not (Test-Path $eye)) { Bad ('找不到护眼时钟文件：' + $eye + '（可能已被微信清理，请重新发一份）') }
            else {
                New-Item -ItemType Directory -Force $EyeDir | Out-Null
                $dst = Join-Path $EyeDir '护眼时钟.exe'
                Get-Process -Name '护眼时钟' -ErrorAction SilentlyContinue | Stop-Process -Force
                Start-Sleep -Milliseconds 500
                Copy-Item $eye $dst -Force
                if (Test-Path ($eye + '.config')) { Copy-Item ($eye + '.config') ($dst + '.config') -Force }
                # 护眼时钟每次启动都会把开机自启改成自己当前的位置
                Start-Process $dst -ArgumentList '/tray'
                Ok ('护眼时钟已挪到 ' + $dst + '，并已重新打开（设置和休息记录都保留）')
            }
        } catch { Bad ('护眼时钟搬家失败：' + $_.Exception.Message) }
    }

    # ---- 6. 捆绑软件残留 ----
    if ($hasJunk) {
        foreach ($p in $junk.Procs) {
            try { Stop-Process -Id $p.Id -Force; Ok ('已结束进程：' + $p.ProcessName) } catch { Bad ('结束进程失败：' + $p.ProcessName + '  ' + $_.Exception.Message) }
        }
        Start-Sleep -Milliseconds 500
        foreach ($v in $junk.RunValues) {
            try {
                $backup.RemovedRun += @{ Hive = $v.Hive; Name = $v.Name; Value = $v.Value }
                $backup | ConvertTo-Json -Depth 5 | Out-File $BackupFile -Encoding utf8
                Remove-ItemProperty -Path $RunKeys[$v.Hive] -Name $v.Name
                Remove-ItemProperty -Path $ApprovedKeys[$v.Hive] -Name $v.Name -ErrorAction SilentlyContinue
                Ok ('已删除开机自启：' + $v.Name)
            } catch { Bad ('删除开机自启失败：' + $v.Name + '  ' + $_.Exception.Message) }
        }
        foreach ($t in $junk.Tasks) {
            try {
                Disable-ScheduledTask -TaskPath $t.TaskPath -TaskName $t.TaskName | Out-Null
                $backup.DisabledTasks += @{ TaskPath = $t.TaskPath; TaskName = $t.TaskName }
                Ok ('已禁用计划任务：' + $t.TaskName)
            } catch { Bad ('禁用计划任务失败：' + $t.TaskName + '  ' + $_.Exception.Message) }
        }
        if ($junk.Folders.Count) { Add-Type -AssemblyName Microsoft.VisualBasic }
        foreach ($d in $junk.Folders) {
            try {
                [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteDirectory($d, 'OnlyErrorDialogs', 'SendToRecycleBin')
                $backup.RecycledFolders += $d
                Ok ('文件夹已移到回收站：' + $d)
            } catch { Bad ('移到回收站失败：' + $d + '  ' + $_.Exception.Message + '（可能还有文件被占用，重启后再运行一次）') }
        }
        $backup | ConvertTo-Json -Depth 5 | Out-File $BackupFile -Encoding utf8
    }

    Say ''
    Say '优化完成！' 'Cyan'
    Say '  · 重启一次电脑，虚拟内存的修改才会生效。' 'Cyan'
    Say '  · 想改回去：再运行一次本脚本，选「还原」。' 'Cyan'
    Say '  · 被禁用的开机自启，也可以在 任务管理器 →「启动」页 里单独重新启用。' 'Cyan'
    Say '  · 微信输入法：建议在它的设置里关掉「自动更新」，不然更新程序以后还会出来。' 'Cyan'
}

# =====================================================================
Say ('一键优化  ' + (Get-Date -Format 'yyyy-MM-dd HH:mm:ss')) 'White'
Say ''
try {
    if ($Undo) { Do-Undo }
    elseif ((Test-Path $BackupFile) -and -not $Yes -and -not $DryRun) {
        Say '这台电脑之前已经优化过。' 'Yellow'
        $c = Read-Host '输入 1 回车 = 再检查/优化一遍；输入 2 回车 = 还原上次的修改；直接回车 = 退出'
        if ($c -eq '1') { Do-Optimize } elseif ($c -eq '2') { Do-Undo } else { Say '已退出。' }
    }
    else { Do-Optimize }
} catch {
    Bad ('出错了：' + $_.Exception.Message)
}
SaveLog
Pause-End
