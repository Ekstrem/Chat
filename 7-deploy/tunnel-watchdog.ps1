# 7-deploy/tunnel-watchdog.ps1 - DEPRECATED (2026-12-01): superseded by the
# Tailscale access (7-deploy/switch-to-tailscale.ps1). The ChatLoopTunnel
# scheduled task was removed at the owner's request. Kept for the case where
# Tailscale is unavailable and the SSH-tunnel fallback is needed again:
# re-register per the instructions below.
#
# Keeps the loop chat SSH tunnel alive (SPOF fix, TE 2026-12-01).
#
# Checks http://127.0.0.1:18090/hc; if unreachable, starts a detached tunnel to
# prod (VPS-1 loopback:8090). Idempotent: a live tunnel is left untouched.
# ASCII-only on purpose: Windows PowerShell 5.1 reads BOM-less .ps1 as ANSI.
#
# Register on the roles machine (Windows):
#   schtasks /Create /TN "ChatLoopTunnel" /SC MINUTE /MO 1 /F ^
#     /TR "\"conhost.exe --headless powershell -NoProfile -ExecutionPolicy Bypass -File C:\Users\About\Documents\GitHub\Chat\7-deploy\tunnel-watchdog.ps1\""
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
if ($hc -eq 200) { Log "healthy (hc=200) - no action"; exit 0 }
Log "hc=$hc - tunnel down, starting"

$ssh = 'C:\Windows\System32\OpenSSH\ssh.exe'
$key = Join-Path $env:USERPROFILE '.ssh\id_ed25519_xdiary'
$sshArgs = '-p 8237 -i "' + $key + '" -o StrictHostKeyChecking=accept-new -o BatchMode=yes ' +
  '-o ServerAliveInterval=30 -o ServerAliveCountMax=4 -o ExitOnForwardFailure=yes ' +
  '-N -L 127.0.0.1:18090:127.0.0.1:8090 deploy@31.192.111.168'
Start-Process -FilePath $ssh -ArgumentList $sshArgs -WindowStyle Hidden
Start-Sleep -Seconds 6

$hc2 = Get-Hc
if ($hc2 -eq 200) { Log "recovered: hc=200"; exit 0 }
Log "after start hc=$hc2 - tunnel did not come up (check key/network/VPS)"
exit 1
