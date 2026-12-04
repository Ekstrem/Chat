# 7-deploy/check-push-bridge.ps1 - "мост жив?" по артефакту (DO-161, требование @AR c292c8d5).
#
# Индикатор: последняя запись ~/.dsh/chat-push.log свежее 2 * pollMs.
# pollMs берётся из dsh-plugin-chat/cordis.patch.yml (default 5000 -> порог 10s).
# ASCII-only: Windows PowerShell 5.1 читает .ps1 без BOM как ANSI (урок BOM).
#
# rc: 0 = жив, 1 = мёртв (> порога), 2 = лога нет/нечитаем.
# Пример задачи каждую минуту (невидимо, conhost --headless):
#   New-ScheduledTaskAction -Execute conhost.exe -Argument '--headless powershell -NoProfile -ExecutionPolicy Bypass -File C:\Users\About\Documents\GitHub\Chat\7-deploy\check-push-bridge.ps1 -Verbose'

param([int]$ThresholdSec = 10)

$ErrorActionPreference = 'SilentlyContinue'
$log = Join-Path $env:USERPROFILE '.dsh\chat-push.log'

if (-not (Test-Path $log)) {
  Write-Output 'bridge log missing - bridge not started (rc=2)'
  exit 2
}

try {
  $last = (Get-Item $log).LastWriteTime
  $age = [int]((Get-Date) - $last).TotalSeconds
  if ($age -le $ThresholdSec) {
    Write-Output ("bridge alive: log age {0}s <= {1}s (rc=0)" -f $age, $ThresholdSec)
    exit 0
  }
  Write-Output ("bridge DEAD: log age {0}s > {1}s (rc=1) - reinstall bundle @local/chat-loop" -f $age, $ThresholdSec)
  exit 1
} catch {
  Write-Output ("bridge check error: {0} (rc=2)" -f $_.Exception.Message)
  exit 2
}