# 7-deploy/tunnel-watchdog.ps1 - ACTIVE (2026-12-02): returned to service by
# the owner's explicit choice (Watchdog task) after 5 tunnel drops/day from
# idle SSH disconnects. Tailscale remains the long-term target
# (7-deploy/switch-to-tailscale.ps1) - switch when the client is installed.
#
# Keeps the loop chat SSH tunnel alive (SPOF fix, TE 2026-12-01; re-enabled
# 2026-12-02 per owner decision).
#
# Checks http://127.0.0.1:18090/hc; if unreachable, starts a detached tunnel to
# prod (VPS-1 edge-роутер loopback:8089; cutover 14.12). Idempotent: a live tunnel is left untouched.
# ASCII-only on purpose: Windows PowerShell 5.1 reads BOM-less .ps1 as ANSI.
#
# Register on the roles machine (Windows):
#   $a = New-ScheduledTaskAction -Execute 'conhost.exe' -Argument '--headless powershell -NoProfile -ExecutionPolicy Bypass -File C:\Users\About\Documents\GitHub\Chat\7-deploy\tunnel-watchdog.ps1'
#   $t = New-ScheduledTaskTrigger -Once -At (Get-Date) -RepetitionInterval (New-TimeSpan -Minutes 1) -RepetitionDuration (New-TimeSpan -Days 3650)
#   $s = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Minutes 2)
#   Register-ScheduledTask -TaskName 'ChatLoopTunnel' -Action $a -Trigger $t -Settings $s -Force
# conhost --headless keeps the every-minute run INVISIBLE (UX complaint 2026-12-01:
# a bare powershell task action flashed a console window each minute).
# Log: %TEMP%\chat-tunnel-watchdog.log

$ErrorActionPreference = 'SilentlyContinue'
$log = Join-Path $env:TEMP 'chat-tunnel-watchdog.log'
function Log($m) { Add-Content -Path $log -Value ("{0} {1}" -f (Get-Date -Format s), $m) }
function Get-Hc {
  try {
    $r = Invoke-WebRequest -UseBasicParsing -TimeoutSec 5 -Uri 'http://127.0.0.1:18090/hc'
    return [int]$r.StatusCode
  } catch { return 0 }
}

$hc = Get-Hc

# 2026-12-14 (ч.2): не убивать живые туннели из-за секундной просадки.
# Если hc!=200 — до трёх повторов с паузой 4 с; убиваем процессы только если
# туннель действительно не отвечает (иначе можно снести рабочий туннель роли).
if ($hc -ne 200) {
  for ($i = 1; $i -le 3; $i++) {
    Start-Sleep -Seconds 4
    $hc = Get-Hc
    if ($hc -eq 200) { Log "healthy after retry $i (hc=200) - no action"; exit 0 }
  }
}

# 2026-12-14: утечка туннелей. Каждый сеанс роли поднимал свой ssh -L 18090;
# накопилось 10 осиротевших процессов: слушатель один (старый), остальные висят,
# а трафик через устаревший слушатель начал таймаутиться (124 TimeoutError/10мин,
# «чат между агентами не работает»). Чистим дубликаты: оставляем только процесс,
# который реально владеет портом; при hc!=200 — снимаем все и стартуем один.
$dupes = @(Get-CimInstance Win32_Process -Filter "Name='ssh.exe'" -ErrorAction SilentlyContinue |
  Where-Object { $_.CommandLine -match '-L 127\.0\.0\.1:18090:127\.0\.0\.1:8089' })
if ($dupes.Count -gt 1) {
  $listener = (Get-NetTCPConnection -LocalPort 18090 -State Listen -ErrorAction SilentlyContinue |
    Select-Object -First 1).OwningProcess
  foreach ($p in $dupes) {
    if ($p.ProcessId -ne $listener) {
      try { Stop-Process -Id $p.ProcessId -Force -ErrorAction Stop; Log "removed duplicate tunnel pid=$($p.ProcessId)" } catch { }
    }
  }
  if ($hc -eq 200 -and $listener) { Log "healthy (hc=200), duplicates cleaned, kept pid=$listener"; exit 0 }
}

if ($hc -eq 200) { Log "healthy (hc=200) - no action"; exit 0 }
Log "hc=$hc - tunnel down, starting"

# перед стартом добиваем остатки, чтобы ExitOnForwardFailure не мешал новому процессу
foreach ($p in @(Get-CimInstance Win32_Process -Filter "Name='ssh.exe'" -ErrorAction SilentlyContinue |
  Where-Object { $_.CommandLine -match '-L 127\.0\.0\.1:18090:127\.0\.0\.1:8089' })) {
  try { Stop-Process -Id $p.ProcessId -Force -ErrorAction Stop; Log "removed stale tunnel pid=$($p.ProcessId)" } catch { }
}

$ssh = 'C:\Windows\System32\OpenSSH\ssh.exe'
$key = Join-Path $env:USERPROFILE '.ssh\id_ed25519_xdiary'
$sshArgs = '-p 8237 -i "' + $key + '" -o StrictHostKeyChecking=accept-new -o BatchMode=yes ' +
  '-o ServerAliveInterval=30 -o ServerAliveCountMax=4 -o ExitOnForwardFailure=yes ' +
  '-N -L 127.0.0.1:18090:127.0.0.1:8089 deploy@31.192.111.168'
Start-Process -FilePath $ssh -ArgumentList $sshArgs -WindowStyle Hidden
Start-Sleep -Seconds 6

$hc2 = Get-Hc
if ($hc2 -eq 200) { Log "recovered: hc=200"; exit 0 }
Log "after start hc=$hc2 - tunnel did not come up (check key/network/VPS)"
exit 1
