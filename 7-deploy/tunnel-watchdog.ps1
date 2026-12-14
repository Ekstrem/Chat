# 7-deploy/tunnel-watchdog.ps1 - ACTIVE: keeps ONE Chat loop SSH tunnel alive.
# Route-aware since 14.12 (AR counterexample ba374285): /hc=200 alone is NOT "healthy"
# if the tunnel points at the wrong target (old monolith 8090 after cutover instead of edge 8089).
#
# Expected target precedence: -TargetPort param > env CHAT_TUNNEL_TARGET_PORT >
# file %USERPROFILE%\.dsh\chat-tunnel-target > default 8089 (edge).
# Explicit rollback: write 8090 to that file (or pass -TargetPort 8090 / set env).
# Foreign listener on 18090 is never killed: watchdog logs and exits.
# ASCII-only on purpose (Windows PowerShell 5.1 reads BOM-less .ps1 as ANSI).
#
# Register on the roles machine (Windows):
#   $a = New-ScheduledTaskAction -Execute 'conhost.exe' -Argument '--headless powershell -NoProfile -ExecutionPolicy Bypass -File C:\Users\About\Documents\GitHub\Chat\7-deploy\tunnel-watchdog.ps1'
#   $t = New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 1) -RepetitionDuration (New-TimeSpan -Days 3650)
#   $s = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Minutes 2)
#   Register-ScheduledTask -TaskName 'ChatLoopTunnel' -Action $a -Trigger $t -Settings $s -Force
# Log: %TEMP%\chat-tunnel-watchdog.log

param(
  [int]$TargetPort = 0,
  [switch]$DryRun
)

$ErrorActionPreference = 'SilentlyContinue'
$log = Join-Path $env:TEMP 'chat-tunnel-watchdog.log'
function Log($m) { Add-Content -Path $log -Value ("{0} {1}" -f (Get-Date -Format s), $m) }

. (Join-Path $PSScriptRoot 'tunnel-watchdog-lib.ps1')
$ExpectedPort = Get-ChatTunnelExpectedPort -ParameterPort $TargetPort

function Get-OurTunnels {
  @(Get-CimInstance Win32_Process -Filter "Name='ssh.exe'" -ErrorAction SilentlyContinue |
    ForEach-Object {
      $port = Get-ChatTunnelPortFromCommandLine -CommandLine $_.CommandLine
      if ($port) { [pscustomobject]@{ Pid = [int]$_.ProcessId; TargetPort = [int]$port; CommandLine = $_.CommandLine } }
    })
}

function Get-ListenerPid {
  $c = Get-NetTCPConnection -LocalPort 18090 -State Listen -ErrorAction SilentlyContinue | Select-Object -First 1
  if ($c) { return [int]$c.OwningProcess }
  return 0
}

function Get-Hc {
  try {
    $r = Invoke-WebRequest -UseBasicParsing -TimeoutSec 5 -Uri 'http://127.0.0.1:18090/hc'
    return [int]$r.StatusCode
  } catch { return 0 }
}

function Kill-Ours([object[]]$procs, [int]$keepPid = 0) {
  foreach ($p in $procs) {
    if ($p.Pid -eq $keepPid) { continue }
    try { Stop-Process -Id $p.Pid -Force -ErrorAction Stop; Log "killed our tunnel pid=$($p.Pid) target=$($p.TargetPort)" } catch { }
  }
}

function Start-ExpectedTunnel {
  $ssh = 'C:\Windows\System32\OpenSSH\ssh.exe'
  $key = Join-Path $env:USERPROFILE '.ssh\id_ed25519_xdiary'
  $sshArgs = '-p 8237 -i "' + $key + '" -o StrictHostKeyChecking=accept-new -o BatchMode=yes ' +
    '-o ServerAliveInterval=30 -o ServerAliveCountMax=4 -o ExitOnForwardFailure=yes ' +
    "-N -L 127.0.0.1:18090:127.0.0.1:$ExpectedPort deploy@31.192.111.168"
  if ($DryRun) { Log "DRY-RUN would start tunnel to $ExpectedPort"; return }
  Start-Process -FilePath $ssh -ArgumentList $sshArgs -WindowStyle Hidden
}

$ourTunnels = Get-OurTunnels
$listenerPid = Get-ListenerPid
$listenerTunnel = $ourTunnels | Where-Object { $_.Pid -eq $listenerPid } | Select-Object -First 1
$listenerIsOurs = [bool]$listenerTunnel
$listenerTarget = $null
if ($listenerTunnel) { $listenerTarget = $listenerTunnel.TargetPort }
$hc = Get-Hc

$decision = Get-ChatTunnelDecision -ExpectedPort $ExpectedPort -ListenerPid $listenerPid -ListenerTargetPort $listenerTarget -ListenerIsOurs $listenerIsOurs -Hc $hc

if ($decision -eq 'foreign') {
  Log "port 18090 owned by foreign pid=$listenerPid (not our ssh tunnel) - no action"
  exit 0
}

if ($decision -eq 'healthy') {
  $dupes = @($ourTunnels | Where-Object { $_.Pid -ne $listenerPid })
  if ($dupes.Count -gt 0) {
    if ($DryRun) { Log "DRY-RUN healthy, duplicates=$($dupes.Count) expected=$ExpectedPort listener=$listenerPid" }
    else { Kill-Ours -procs $dupes; Log "healthy route target=$ExpectedPort hc=200; removed duplicates=$($dupes.Count)" }
  } else { Log "healthy route target=$ExpectedPort hc=200 pid=$listenerPid" }
  exit 0
}

if ($decision -eq 'start') {
  Log "hc=$hc, no listener on 18090 - starting tunnel to $ExpectedPort"
  Kill-Ours -procs $ourTunnels
  Start-ExpectedTunnel
  Start-Sleep -Seconds 6
  $newPid = Get-ListenerPid
  $newPort = $null
  foreach ($t in (Get-OurTunnels)) { if ($t.Pid -eq $newPid) { $newPort = $t.TargetPort } }
  $hc2 = Get-Hc
  if ($hc2 -eq 200 -and $newPort -eq $ExpectedPort) { Log "recovered: hc=200 target=$ExpectedPort pid=$newPid"; exit 0 }
  Log "after start hc=$hc2 target=$newPort (expected $ExpectedPort) - check key/network/VPS"
  exit 1
}

# decision switch: route points to wrong target or /hc failed on correct target.
if ($listenerTarget -eq $ExpectedPort -and $hc -ne 200) {
  Log "route target=$ExpectedPort correct but hc=$hc - retrying health"
  for ($i = 1; $i -le 3; $i++) {
    Start-Sleep -Seconds 4
    $hc = Get-Hc
    if ($hc -eq 200) { Log "healthy after retry $i (hc=200) target=$ExpectedPort"; exit 0 }
  }
}
Log "switch needed: listener=$listenerPid target=$listenerTarget expected=$ExpectedPort hc=$hc"
if ($DryRun) { Log "DRY-RUN would switch to target=$ExpectedPort"; exit 0 }
Kill-Ours -procs $ourTunnels
Start-Sleep -Seconds 1
Start-ExpectedTunnel
Start-Sleep -Seconds 6
$newPid = Get-ListenerPid
$newPort = $null
foreach ($t in (Get-OurTunnels)) { if ($t.Pid -eq $newPid) { $newPort = $t.TargetPort } }
$hc2 = Get-Hc
if ($hc2 -eq 200 -and $newPort -eq $ExpectedPort) { Log "switched: hc=200 target=$ExpectedPort pid=$newPid"; exit 0 }
Log "after switch hc=$hc2 target=$newPort (expected $ExpectedPort) - FAILED"
exit 1
