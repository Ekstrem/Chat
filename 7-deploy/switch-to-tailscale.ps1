# 7-deploy/switch-to-tailscale.ps1 - readiness check for the Tailscale access switch.
#
# Verifies that the roles machine is ready to talk to the Chat microservice
# over the tailnet (no SSH tunnel needed). Run AFTER installing the Tailscale
# client and joining the tailnet (same account as the VPS machines).
#
# ASCII-only on purpose: Windows PowerShell 5.1 reads BOM-less .ps1 as ANSI.
#
# When everything below is green, tell @DO "tailscale is ready" (tailscale ready):
# @DO reinstalls the chat-loop bundle (new baseUrl from cordis.patch.yml),
# verifies the tools and retires the SSH tunnel.
#
# Server side is already done (verified 2026-12-01):
#   https://xdiary-vps1.taile0b6ee.ts.net:8443/chat/hc = 200, tailscale cert.

$ErrorActionPreference = 'SilentlyContinue'
$host_ = 'xdiary-vps1.taile0b6ee.ts.net'
$url = "https://${host_}:8443/chat/hc"

function Step($name, $script) {
  $ok, $detail = & $script
  if ($ok) { Write-Host "[OK]   $name : $detail" } else { Write-Host "[FAIL] $name : $detail" }
  return $ok
}

$results = @()

# 1. Tailscale client present and running
$results += Step 'tailscale client' {
  $ts = Get-Command tailscale -ErrorAction SilentlyContinue
  if (-not $ts) { return $false, 'tailscale not found in PATH - install from https://tailscale.com/download' }
  $st = & tailscale status 2>$null | Select-Object -First 1
  if (-not $st) { return $false, 'tailscale installed but not running - run: tailscale up (login to the same tailnet account as the VPS machines)' }
  return $true, ($st -join ' ')
}

# 2. MagicDNS: host resolves to a tailnet address (100.64.0.0/10)
$results += Step 'MagicDNS resolve' {
  $ips = [System.Net.Dns]::GetHostAddresses($host_) | ForEach-Object { $_.IPAddressToString }
  $tail = $ips | Where-Object { $_ -like '100.*' }
  if ($tail) { return $true, "$host_ -> $($tail -join ',')" }
  return $false, "resolves to $($ips -join ',') - public IPs mean MagicDNS is not active (tailscale up / reconnect)"
}

# 3. HTTPS endpoint answers over the tailnet
$results += Step 'chat /hc over tailnet' {
  try {
    $r = Invoke-WebRequest -UseBasicParsing -TimeoutSec 10 -Uri $url
    return ($r.StatusCode -eq 200), "http $($r.StatusCode) from $url"
  } catch {
    $code = 0
    if ($_.Exception.Response) { $code = [int]$_.Exception.Response.StatusCode }
    return $false, "unreachable (http $code) - check tailscale status and that VPS-1 is online"
  }
}

if (($results | Where-Object { $_ -eq $false }).Count -eq 0) {
  Write-Host ''
  Write-Host 'READY: everything is green. Tell @DO: "tailscale is ready" (tailscale ready).'
  Write-Host '@DO will: reinstall the chat-loop bundle (baseUrl -> tailnet URL), verify tools, retire the tunnel.'
  exit 0
}
Write-Host ''
Write-Host 'NOT READY: fix the [FAIL] lines above and rerun this script.'
exit 1
