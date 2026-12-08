#!/usr/bin/env bash
# chat-cpu-watchdog.sh — защита от троттлинга хостера (решение владельца 08.12.2026).
#
# Зачем: при ошибке миграции сервис/БД уходили в CPU-шторм; хостер троттлит VPS при
# устойчивой нагрузке >80% за 30 минут. Сторож гарантирует, что мы до этого не дойдём.
#
# Как работает (на этом хосте podman 3.4.4 без `podman update --cpus`, поэтому
# регулируем cgroup-квоту пользовательского слайса — она покрывает ВСЕ наши контейнеры):
#
#  1) сэмплирует загрузку CPU нашего слайса напрямую из cgroup v2 (usage_usec), а не
#     парсингом вывода podman — работает на любой версии podman;
#  2) при устойчивой нагрузке выше HIGH_CPU% в течение HIGH_WINDOW минут подряд —
#     снижает квоту слайса до LOW_QUOTA (это мгновенно и обратимо, действует на весь
#     наш workload: chat + xdiary);
#  3) при спаде ниже RECOVER_CPU% — возвращает NORMAL_QUOTA;
#  4) ловит падения контейнера chat-app (status != running) и пишет ALERT;
#  5) всё пишет в лог с временем.
#
# Запуск: systemd timer каждые 60 с (chat-cpu-watchdog.timer).
# Настройки: /opt/chat/7-deploy/chat-watchdog.env
#
# Переменные:
#   SLICE=user.slice        cgroup-слайс, за которым следим
#   CONTAINER=chat-app      контейнер, за падением которого следим
#   HIGH_CPU=60             порог нагрузки, % от всех ядер хоста
#   HIGH_WINDOW=15          сколько минут подряд выше порога
#   LOW_QUOTA=80%           квота слайса при тревоге (0.8 ядра)
#   NORMAL_QUOTA=300%       штатная квота слайса (3 ядра из 4 = 75% хоста)
#   RECOVER_CPU=20          ниже какого % считаем нормой
#   LOG_FILE=~/.chat-cpu-watchdog.log

set -uo pipefail

SLICE="${SLICE:-user.slice}"
CONTAINER="${CONTAINER:-chat-app}"
HIGH_CPU="${HIGH_CPU:-60}"
HIGH_WINDOW="${HIGH_WINDOW:-15}"
LOW_QUOTA="${LOW_QUOTA:-80%}"
NORMAL_QUOTA="${NORMAL_QUOTA:-300%}"
RECOVER_CPU="${RECOVER_CPU:-20}"
LOG_FILE="${LOG_FILE:-$HOME/.chat-cpu-watchdog.log}"
STATE_FILE="${STATE_FILE:-$HOME/.chat-cpu-watchdog.state}"

SLICE_PATH="/sys/fs/cgroup/${SLICE}"
P=""
podman info >/dev/null 2>&1 || P="sudo -n"

log() { echo "$(date -Is) $*" >> "$LOG_FILE"; }

NPROC="$(nproc)"
STREAK=0; CAPPED=0; DOWNCOUNT=0
# shellcheck disable=SC1090
[ -f "$STATE_FILE" ] && . "$STATE_FILE"
save_state() { printf 'STREAK=%s\nCAPPED=%s\nDOWNCOUNT=%s\n' "$STREAK" "$CAPPED" "$DOWNCOUNT" > "$STATE_FILE"; }

# --- загрузка CPU нашего слайса, % от всех ядер ---
read_usage() { awk '/usage_usec/{print $2}' "$SLICE_PATH/cpu.stat" 2>/dev/null; }
U1="$(read_usage)"; T1="$(date +%s%N)"
sleep 3
U2="$(read_usage)"; T2="$(date +%s%N)"

if [ -z "${U1:-}" ] || [ -z "${U2:-}" ]; then
  log "WARN не читается $SLICE_PATH/cpu.stat — сторож не может измерять нагрузку"
  exit 1
fi

DU=$((U2 - U1)); DT=$(( (T2 - T1) / 1000 ))   # микросекунды
[ "$DT" -le 0 ] && DT=1
CORES_X100=$(( DU * 100 / DT ))                # загрузка в сотых долях ядра
CPU=$(( CORES_X100 / NPROC ))                  # % от всех ядер хоста

# --- 1) падение контейнера ---
STATUS="$($P podman inspect "$CONTAINER" --format '{{.State.Status}}' 2>/dev/null || echo missing)"
if [ "$STATUS" != "running" ]; then
  DOWNCOUNT=$((DOWNCOUNT + 1))
  log "ALERT $CONTAINER в состоянии '$STATUS' (подряд ${DOWNCOUNT} замеров), загрузка слайса ${CPU}%"
  if [ "$DOWNCOUNT" -eq 3 ]; then
    log "ALERT $CONTAINER не поднимается — деплой/миграции? Смотри: podman logs $CONTAINER"
  fi
  save_state
  exit 0
fi
DOWNCOUNT=0

# --- 2) нагрузка ---
if [ "$CPU" -ge "$HIGH_CPU" ]; then
  STREAK=$((STREAK + 1))
  log "WARN загрузка ${CPU}% (порог ${HIGH_CPU}%) — подряд ${STREAK}/${HIGH_WINDOW} мин"
  if [ "$STREAK" -ge "$HIGH_WINDOW" ] && [ "$CAPPED" = "0" ]; then
    log "ACTION устойчивая нагрузка ${STREAK} мин — снижаю квоту ${SLICE} до ${LOW_QUOTA}"
    if sudo -n systemctl set-property "$SLICE" "CPUQuota=${LOW_QUOTA}" >/dev/null 2>&1; then
      CAPPED=1
      log "OK квота снижена (проверка: $(cat "$SLICE_PATH/cpu.max" 2>/dev/null))"
    else
      log "ERR не удалось снизить квоту (нужен sudo для systemctl set-property)"
    fi
  fi
else
  if [ "$CAPPED" = "1" ] && [ "$CPU" -le "$RECOVER_CPU" ]; then
    log "OK нагрузка спала (${CPU}%) — возвращаю квоту ${SLICE} до ${NORMAL_QUOTA}"
    if sudo -n systemctl set-property "$SLICE" "CPUQuota=${NORMAL_QUOTA}" >/dev/null 2>&1; then
      CAPPED=0
      log "OK квота возвращена (проверка: $(cat "$SLICE_PATH/cpu.max" 2>/dev/null))"
    else
      log "ERR не удалось вернуть квоту"
    fi
  fi
  STREAK=0
fi

save_state