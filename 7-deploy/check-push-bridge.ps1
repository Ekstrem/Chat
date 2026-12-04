# 7-deploy/check-push-bridge.ps1 - "мост жив?" по артефакту (DO-161, @AR c292c8d5 + канон heartbeat 53c5c28a).
#
# Основной индикатор: per-session heartbeat от моста (BE 5e7bf908)
#   ~/.dsh/chat-loop/<sessionId>.heartbeat.json {sessionId, role, product, at, pollMs, lastPollOk}
# Один писатель на сессию, обновление в finally каждого safePoll (вкл. failed poll).
# "мост жив" = существует хотя бы один heartbeat-файл со свежестью at <= 2*pollMs
#   (порядок: сначала pollMs из самого файла, иначе дефолт 10s) и lastPollOk=true.
# Фолбэк (до выкатки heartbeat @BE): свежесть chat-push.log <= 30 мин (interim, тихий чат не ложно-мёртв).
# ASCII-only (урок BOM).
#
# rc: 0 = жив, 1 = мёртв (heartbeat/log устарели), 2 = нет артефактов (не проверяемо).

param()

$ErrorActionPreference = 'SilentlyContinue'
$dir = Join-Path $env:USERPROFILE '.dsh\chat-loop'
$log = Join-Path $env:USERPROFILE '.dsh\chat-push.log'
$INTERIM_LOG_MAX_SEC = 1800   # 30 мин, пока нет heartbeat @BE

function Get-Heartbeat {
  if (-not (Test-Path $dir)) { return $null }
  $files = Get-ChildItem $dir -Filter '*.heartbeat.json' -ErrorAction SilentlyContinue
  if (-not $files) { return $null }
  $candidates = @()
  foreach ($f in $files) {
    try {
      $h = Get-Content $f.FullName -Raw -Encoding UTF8 | ConvertFrom-Json
      if (-not $h.at) { continue }
      $candidates += [pscustomobject]@{
        at = [int64]$h.at
        pollMs = if ($h.pollMs -and $h.pollMs -gt 0) { [int]$h.pollMs } else { 10000 }
        ok = if ($null -eq $h.lastPollOk) { $true } else { [bool]$h.lastPollOk }
      }
    } catch {}
  }
  if (-not $candidates) { return $null }
  return $candidates
}

# 1) heartbeat-индикатор (после фикса @BE)
$hb = Get-Heartbeat
if ($hb) {
  $live = $hb | Where-Object { $_.ok -and (([DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds() - $_.at) -le 2 * $_.pollMs) }
  if ($live) {
    Write-Output ("bridge alive: heartbeat from {0} session(s), latest age ok (rc=0)" -f $live.Count)
    exit 0
  }
  Write-Output ("bridge DEAD: no fresh heartbeat (newest at {0} ms vs now {1} ms; 2*pollMs threshold per file) (rc=1)" `
    -f (($hb | Measure-Object -Property at -Maximum).Maximum), [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds())
  exit 1
}

# 2) фолбэк: свежесть лога (interim, до heartbeat @BE)
if (Test-Path $log) {
  $age = [int]((Get-Date) - (Get-Item $log).LastWriteTime).TotalSeconds
  if ($age -le $INTERIM_LOG_MAX_SEC) {
    Write-Output ("bridge alive (interim): log age {0}s <= 30m (rc=0)" -f $age)
    exit 0
  }
  Write-Output ("bridge DEAD (interim): log age {0}s > 30m (rc=1) - reinstall bundle @local/chat-loop" -f $age)
  exit 1
}

Write-Output 'bridge artifacts missing (no heartbeat files, no chat-push.log) - not verifiable (rc=2)'
exit 2