param([switch]$Check,[switch]$Rollback,[string]$Root='C:\Users\<user>',[string]$Data='D:\Agent\Codex\Data',[switch]$Test)
# 把 Codex 的数据从 C 盘换到 D 盘：补同步 -> 逐文件核对 -> C 盘原件改名保留 -> 原位置做成指向 D 盘的链接。
# 从不删除 C 盘原件。某个文件夹被占用或核对不过，就跳过它、保持原样，可以重复运行。
$ErrorActionPreference='Stop'
$pkg="$Root\AppData\Local\Packages\OpenAI.Codex_2p2nqsd0c76g0\LocalCache"
$map=[ordered]@{
  Home="$Root\.codex"; Runtimes="$Root\.cache\codex-runtimes"; LocalOpenAI="$Root\AppData\Local\OpenAI"
  ChatGPT="$Root\Documents\ChatGPT"; PackageLocal="$pkg\Local"; PackageRoaming="$pkg\Roaming" }
$suffix='.c-bak-20261202'
$logFile="$Data\switch.log"
$sha=[Security.Cryptography.SHA256]::Create()

function Say($m,$c='Gray'){ Write-Host $m -ForegroundColor $c; if(Test-Path -LiteralPath $Data){ Add-Content -LiteralPath $logFile -Value ("{0:yyyy-MM-dd HH:mm:ss} {1}" -f (Get-Date),$m) -Encoding UTF8 } }
function IsLink($p){ $i=Get-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue; [bool]($i -and ($i.Attributes -band [IO.FileAttributes]::ReparsePoint)) }
function PointsTo($p,$dst){   # 必须是 junction，而且正好指向 $dst
  $i=Get-Item -LiteralPath $p -Force -ErrorAction SilentlyContinue
  [bool]($i -and $i.LinkType -eq 'Junction' -and ([string]@($i.Target)[0]).TrimEnd('\') -ieq $dst) }
function AssertReal($p){      # 这个路径和它的每一级上层都不能是链接
  for($d=New-Object IO.DirectoryInfo $p; $d; $d=$d.Parent){ if($d.Exists -and ($d.Attributes -band [IO.FileAttributes]::ReparsePoint)){ throw "$($d.FullName) 是链接，没动" } } }
function Long($p){ '\\?\'+$p }   # 有些文件路径超过 260 个字符
function Files($r){              # 相对路径 -> 完整路径，不走进链接
  $o=@{}; $q=New-Object 'Collections.Generic.Stack[string]'; $q.Push((Long $r)); $n=(Long $r).Length
  while($q.Count){ foreach($i in (New-Object IO.DirectoryInfo ($q.Pop())).GetFileSystemInfos()){
    if($i.Attributes -band [IO.FileAttributes]::ReparsePoint){ continue }
    if($i -is [IO.DirectoryInfo]){ $q.Push($i.FullName) } else { $o[$i.FullName.Substring($n)]=$i.FullName } } }
  $o }
function Links($r){              # 里面的链接：相对路径 -> 类型|指向
  $o=@{}; $q=New-Object 'Collections.Generic.Stack[string]'; $q.Push((Long $r)); $n=(Long $r).Length
  while($q.Count){ foreach($i in (New-Object IO.DirectoryInfo ($q.Pop())).GetFileSystemInfos()){
    if($i.Attributes -band [IO.FileAttributes]::ReparsePoint){ $rel=$i.FullName.Substring($n); $g=Get-Item -LiteralPath ($r+$rel) -Force; $o[$rel]="$($g.LinkType)|$([string]@($g.Target)[0])" }
    elseif($i -is [IO.DirectoryInfo]){ $q.Push($i.FullName) } } }
  $o }
function Hash($p){ $s=New-Object IO.FileStream $p,'Open','Read','ReadWrite'; try{ [BitConverter]::ToString($sha.ComputeHash($s)) } finally { $s.Dispose() } }
function Blockers($src){ @(Get-CimInstance Win32_Process | Where-Object { ($_.ExecutablePath -and $_.ExecutablePath.StartsWith("$src\",[StringComparison]::OrdinalIgnoreCase)) -or (-not $Test -and $_.Name -match '^(ChatGPT|codex|codex-code-mode-host|codex-computer-use.*|node_repl)\.exe$') } | ForEach-Object { "$($_.Name)($($_.ProcessId))" } | Select-Object -Unique) }

function SwitchOne($k,$src){
  $dst="$Data\$k"; $bak=$src+$suffix
  if(PointsTo $src $dst){ Say "[$k] 已经换好了" Green; return }
  if(IsLink $src){ Say "[$k] 原位置是别的链接，没动，请告诉 Claude" Red; return }
  if(-not(Test-Path -LiteralPath $src)){ Say "[$k] C 盘没有这个文件夹，跳过" Yellow; return }
  if(Test-Path -LiteralPath $bak){ Say "[$k] 已经有一份 $bak，没动，请告诉 Claude" Red; return }
  AssertReal $src; AssertReal $dst
  $b=@(Blockers $src)
  if($b.Count){ Say "[$k] 还有程序在用：$($b -join ', ')，先跳过" Yellow; return }
  $ln=Links $src; $odd=@($ln.Values | Where-Object { $_ -notlike 'Junction|*' })
  if($odd.Count){ Say "[$k] 里面有 $($odd.Count) 个特殊链接，没动，请告诉 Claude" Red; return }
  if($Check){ Say "[$k] 可以换" Green; return }
  Say "[$k] 正在补同步…"
  robocopy $src $dst /MIR /COPY:DAT /DCOPY:DAT /SJ /R:1 /W:1 /MT:8 /NFL /NDL /NP /NJH /NJS | Out-Null
  if($LASTEXITCODE -ge 8){ Say "[$k] 同步没全部成功（$LASTEXITCODE），先跳过，C 盘保持原样" Red; return }
  $acl=[IO.Directory]::GetAccessControl($src,'Access'); $acl.SetAccessRuleProtection($true,$true)
  $new=New-Object Security.AccessControl.DirectorySecurity; $new.SetSecurityDescriptorSddlForm($acl.GetSecurityDescriptorSddlForm('Access'),'Access'); [IO.Directory]::SetAccessControl($dst,$new)
  Say "[$k] 正在逐个文件核对…"
  $a=Files $src; $c=Files $dst; $ld=Links $dst
  # 有的文件（如 sqlite 的 -shm）内容变了但大小和时间没变，robocopy 会漏；内容不同就强制再复制一次、再核对
  $bad=@(foreach($r in $a.Keys){ if(-not $c.ContainsKey($r)){ $r; continue }; $h=Hash $a[$r]; if($h -ne (Hash $c[$r])){ [IO.File]::Copy($a[$r],$c[$r],$true); if((Hash $a[$r]) -ne (Hash $c[$r])){ $r } } }) + @(foreach($r in $ln.Keys){ if($ld[$r] -ne $ln[$r]){ $r } })
  $extra=@($c.Keys | Where-Object { -not $a.ContainsKey($_) }) + @($ld.Keys | Where-Object { -not $ln.ContainsKey($_) })
  if($bad.Count -or $extra.Count){ Say "[$k] 有 $($bad.Count) 个不一样、$($extra.Count) 个多余，先跳过。例：$(@($bad+$extra)[0..2] -join '; ')" Red; return }
  $moved=$false
  # agent-bridge 的后台程序一直盯着 .codex\sessions。停掉它，趁它还没被自动拉起来马上改名（消息在数据库里，不会丢）
  $brokerCmd=if($Test){ 'fake-broker-daemon' } else { 'agent-bridge.*cli\.mjs"?\s+"?broker-daemon|Agent[\\/]tools.*cli\.mjs"?\s+"?broker-daemon' }
  for($try=0; $try -lt 5 -and -not $moved; $try++){
    try { [IO.Directory]::Move($src,$bak); $moved=$true } catch {
      if($k -eq 'Home'){
        $bk=@(Get-CimInstance Win32_Process -Filter "Name='node.exe'" | Where-Object { $_.CommandLine -match $brokerCmd })
        foreach($p in $bk){ Say "[$k] 先停一下 agent-bridge 后台程序($($p.ProcessId))，它会自己重新启动"; Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue }
        for($n=0; $n -lt 40 -and -not $moved; $n++){ try { [IO.Directory]::Move($src,$bak); $moved=$true } catch { Start-Sleep -Milliseconds 50 } } }
      if(-not $moved -and $try -lt 4){ Start-Sleep -Seconds 2 } } }
  if(-not $moved){
    Say "[$k] 有程序占着这个文件夹，正在找是谁…" Yellow
    . "$PSScriptRoot\holders.ps1"
    $h=@(Get-Holders $src)
    foreach($x in $h){ Say "    $($x.Name)($($x.Id)) 占着 $($x.Path) | $($x.Cmd)" Yellow }
    if(-not $h.Count){ Say '    没找到，可能是系统程序' Yellow }
    Say "[$k] 先跳过，C 盘保持原样。没有结束任何程序，请把上面的内容告诉 Claude" Yellow; return }
  try {
    New-Item -ItemType Junction -Path $src -Target $dst | Out-Null
    if(-not(PointsTo $src $dst)){ throw '链接没指向 D 盘' }
    $nonce=[guid]::NewGuid().ToString('N'); $name="\.switch-$nonce"; $x=[Text.Encoding]::ASCII.GetBytes($nonce)
    $s=New-Object IO.FileStream ($src+$name),'CreateNew','Write'; try{ $s.Write($x,0,$x.Length) } finally { $s.Dispose() }
    $got=if([IO.File]::Exists($dst+$name)){ [IO.File]::ReadAllText($dst+$name) }
    [IO.File]::Delete($src+$name)
    if($got -cne $nonce){ throw '写进去没到 D 盘' }
  } catch {
    if(PointsTo $src $dst){ [IO.Directory]::Delete($src) }
    [IO.Directory]::Move($bak,$src); Say "[$k] 换链接失败，已恢复原样：$_" Red; return }
  Say "[$k] 换好了，$($a.Count) 个文件全部一致。C 盘原件改名为 $bak" Green
}
function RollOne($k,$src){
  $dst="$Data\$k"; $bak=$src+$suffix
  if(-not(Test-Path -LiteralPath $bak)){ Say "[$k] 没换过，不用改回"; return }
  if(-not(PointsTo $src $dst)){ Say "[$k] 原位置不是我们做的链接，没动，请告诉 Claude" Red; return }
  $b=@((Blockers $src)+(Blockers $dst) | Select-Object -Unique); if($b.Count){ Say "[$k] 还有程序在用：$($b -join ', ')，先跳过" Yellow; return }
  $keep="$dst.rolled-{0:yyyyMMddHHmmss}" -f (Get-Date)   # 挪开 D 盘那份，免得再次切换时被覆盖
  [IO.Directory]::Move($dst,$keep)
  [IO.Directory]::Delete($src); [IO.Directory]::Move($bak,$src)
  Say "[$k] 已改回 C 盘。D 盘那份留在 $keep（换过去之后新产生的内容只在那里）" Green
}

if(-not $Test -and ($Root -ne 'C:\Users\<user>' -or $Data -ne 'D:\Agent\Codex\Data')){ throw '路径不对，没动' }
AssertReal $Data
if(-not $Check -and -not $Test -and (Get-Process ChatGPT,codex -ErrorAction SilentlyContinue)){ Say '请先完全退出 ChatGPT（右下角托盘图标也要退出），再运行一次。现在什么都没改。' Yellow; return }
$svc=$null
if(-not $Check -and -not $Test){ $svc=Get-Service 'CodexSandboxService.OpenAI.Codex' -ErrorAction SilentlyContinue }
$was=($svc -and $svc.Status -eq 'Running')
try {
  if($was){ try{ Stop-Service -Name $svc.Name -Force }catch{ Say "沙盒服务没停下来，继续试：$_" Yellow } }
  foreach($k in $map.Keys){ try{ if($Rollback){ RollOne $k $map[$k] } else { SwitchOne $k $map[$k] } } catch { Say "[$k] 出错，没继续：$_" Red } }
} finally { if($was){ try{ Start-Service -Name $svc.Name }catch{ Say "沙盒服务没启动起来，重启电脑会自动启动：$_" Yellow } } }
Say '结束。'
