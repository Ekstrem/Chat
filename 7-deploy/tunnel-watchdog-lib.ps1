# 7-deploy/tunnel-watchdog-lib.ps1 - decision logic for Chat loop tunnel watchdog.
# ASCII-only on purpose (Windows PowerShell 5.1 reads BOM-less .ps1 as ANSI).
# Pure functions here are covered by 7-deploy/tests/tunnel-watchdog-tests.ps1.

function Get-ChatTunnelExpectedPort {
  # Explicit target: parameter > env CHAT_TUNNEL_TARGET_PORT > file ~/.dsh/chat-tunnel-target > default edge 8089.
  param(
    [int]$ParameterPort = 0,
    [string]$EnvPort = $env:CHAT_TUNNEL_TARGET_PORT,
    [string]$File = (Join-Path $env:USERPROFILE '.dsh\chat-tunnel-target')
  )
  if ($ParameterPort -gt 0) { return $ParameterPort }
  if ($EnvPort -and $EnvPort -match '^\d+$') { return [int]$EnvPort }
  try {
    if (Test-Path $File) {
      $raw = (Get-Content -Path $File -ErrorAction Stop | Select-Object -First 1)
      if ($raw -and $raw.Trim() -match '^\d+$') { return [int]$raw.Trim() }
    }
  } catch { }
  return 8089
}

function Get-ChatTunnelPortFromCommandLine {
  param([string]$CommandLine)
  if (-not $CommandLine) { return $null }
  $m = [regex]::Match($CommandLine, '127\.0\.0\.1:18090:127\.0\.0\.1:(\d+)')
  if ($m.Success) { return [int]$m.Groups[1].Value }
  return $null
}

function Get-ChatTunnelDecision {
  # Returns one of: healthy | duplicate | switch | start | foreign
  param(
    [int]$ExpectedPort,
    [int]$ListenerPid,
    [AllowNull()][object]$ListenerTargetPort,
    [bool]$ListenerIsOurs,
    [int]$Hc,
    [bool]$HcRetryPending = $false
  )
  if ($ListenerPid -and -not $ListenerIsOurs) { return 'foreign' }
  if (-not $ListenerPid) { return 'start' }
  $target = 0
  if ($null -ne $ListenerTargetPort) { $target = [int]$ListenerTargetPort }
  if ($target -ne $ExpectedPort) { return 'switch' }
  if ($Hc -ne 200) {
    if ($HcRetryPending) { return 'switch' }
    return 'switch'
  }
  return 'healthy'
}

function Get-ChatTunnelSwitchNeeded {
  param([int]$ExpectedPort, [AllowNull()][object]$ListenerTargetPort)
  if ($null -eq $ListenerTargetPort) { return $true }
  return ([int]$ListenerTargetPort -ne $ExpectedPort)
}
