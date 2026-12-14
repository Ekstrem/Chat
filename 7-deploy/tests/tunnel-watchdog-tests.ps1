# 7-deploy/tests/tunnel-watchdog-tests.ps1 - regression for route-aware decision logic.
# Run: powershell -NoProfile -ExecutionPolicy Bypass -File 7-deploy\tests\tunnel-watchdog-tests.ps1
# ASCII-only.

$lib = Join-Path (Split-Path $PSScriptRoot -Parent) 'tunnel-watchdog-lib.ps1'
. $lib

$cases = @(
  @{ Name = 'old route (8090) hc=200, expected 8089 -> switch'; Expected = 8089; ListenerPid = 111; Target = 8090; Ours = $true; Hc = 200; Want = 'switch' },
  @{ Name = 'correct route (8089) hc=200 -> healthy'; Expected = 8089; ListenerPid = 111; Target = 8089; Ours = $true; Hc = 200; Want = 'healthy' },
  @{ Name = 'explicit rollback: expected 8090, route 8090 hc=200 -> healthy'; Expected = 8090; ListenerPid = 111; Target = 8090; Ours = $true; Hc = 200; Want = 'healthy' },
  @{ Name = 'foreign listener (not our ssh) -> foreign'; Expected = 8089; ListenerPid = 222; Target = $null; Ours = $false; Hc = 200; Want = 'foreign' },
  @{ Name = 'no listener -> start'; Expected = 8089; ListenerPid = 0; Target = $null; Ours = $false; Hc = 0; Want = 'start' },
  @{ Name = 'correct target but hc=0 -> switch'; Expected = 8089; ListenerPid = 111; Target = 8089; Ours = $true; Hc = 0; Want = 'switch' }
)

$fail = 0
foreach ($c in $cases) {
  $got = Get-ChatTunnelDecision -ExpectedPort $c.Expected -ListenerPid $c.ListenerPid -ListenerTargetPort $c.Target -ListenerIsOurs $c.Ours -Hc $c.Hc
  if ($got -eq $c.Want) { Write-Host ("PASS: {0}" -f $c.Name) }
  else { Write-Host ("FAIL: {0} (want {1}, got {2})" -f $c.Name, $c.Want, $got); $fail++ }
}

# expected-port resolution: param > env > file > default
$tmp = Join-Path $env:TEMP ('chat-tunnel-target-test-' + [guid]::NewGuid().ToString('N'))
Set-Content -Path $tmp -Value '8090'
$fromFile = Get-ChatTunnelExpectedPort -File $tmp
$fromParam = Get-ChatTunnelExpectedPort -ParameterPort 8089 -File $tmp
$fromDefault = Get-ChatTunnelExpectedPort -File (Join-Path $env:TEMP 'no-such-target-file')
Remove-Item $tmp -ErrorAction SilentlyContinue
Write-Host ("PASS/FAIL: file 8090 => {0}; param 8089 => {1}; default => {2}" -f $fromFile, $fromParam, $fromDefault)
if ($fromFile -ne 8090) { $fail++ }
if ($fromParam -ne 8089) { $fail++ }
if ($fromDefault -ne 8089) { $fail++ }

# command line parsing
$p = Get-ChatTunnelPortFromCommandLine -CommandLine 'ssh.exe -L 127.0.0.1:18090:127.0.0.1:8089 deploy@host'
$p2 = Get-ChatTunnelPortFromCommandLine -CommandLine 'ssh.exe -L 127.0.0.1:18090:127.0.0.1:8090 deploy@host'
if ($p -eq 8089 -and $p2 -eq 8090) { Write-Host 'PASS: command line parsing' } else { Write-Host 'FAIL: command line parsing'; $fail++ }

if ($fail -gt 0) { Write-Host ("FAILED: {0}" -f $fail); exit 1 }
Write-Host 'ALL PASS'
exit 0
