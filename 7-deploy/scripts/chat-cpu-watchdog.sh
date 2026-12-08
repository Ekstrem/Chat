#!/usr/bin/env bash
# chat-cpu-watchdog.sh — защита от троттлинга хостера (решение владельца 08.12.2026).
#
# Зачем: при ошибке миграции сервис/БД уходили в CPU-шторм; хостер троттлит VPS при
# устойчивой нагрузке >80% за 30 минут. Сторож гарантирует, что мы до этого не дойдём:
#
#  1) сэмплирует CPU контейнера chat-app (и xdiary-pg, если задан PG_CONTAINER);
#  2) при устойчивой нагрузке выше HIGH_CPU% в течение HIGH_WINDOW подряд —
#     снижает потолок CPU контейнера (podman update --cpus LOW_CPUS), это действует
#     мгновенно и обратимо;
#  3) при возврате к норме (ниже RECOVER%) — возвращает исходный потолок;
#  4) при цикле перезапусков (рост RestartCount / частые смены StartedAt) —
#     останавливает контейнер: лучше лежать и ждать человека, чем жечь CPU;
#  5) всё пишет в лог с временем, чтобы утром было видно, что и почему произошло.
#
# Запуск: systemd timer каждые 60 с, либо cron: * * * * * /opt/chat/7-deploy/scripts/chat-cpu-watchdog.sh
#
# Переменные (можно задать в /opt/chat/7-deploy/chat-watchdog.env):
#   CONTAINER=chat-app     PG_CONTAINER=xdiary-pg
#   HIGH_CPU=70            порог тревоги, %
#   HIGH_WINDOW=15         сколько минут подряд держится выше порога
#   LOW_CPUS=0.5           какой потолок ставить при тревоге
#   NORMAL_CPUS=1.5        какой потолок возвращать
#   RECOVER_CPU=25         ниже какого % считаем нормой
#   LOG_FILE=~/.chat-cpu-watchdog.log

set -uo pipefail

CONTAINER="${CONTAINER:-chat-app}"
PG_CONTAINER="${PG_CONTAINER:-}"
HIGH_CPU="${HIGH_CPU:-70}"
HIGH_WINDOW="${HIGH_WINDOW:-15}"
LOW_CPUS="${LOW_CPUS:-0.5}"
NORMAL_CPUS="${NORMAL_CPUS:-1.5}"
RECOVER_CPU="${RECOVER_CPU:-25}"
LOG_FILE="${LOG_FILE:-$HOME/.chat-cpu-watchdog.log}"
STATE_FILE="${STATE_FILE:-$HOME/.chat-cpu-watchdog.state}"

P=""
if ! podman info >/dev/null 2>&1; then P="sudo -n"; fi

log() { echo "$(date -Is) $*" >> "$LOG_FILE"; }

# --- сэмпл CPU контейнера (%) ---
cpu_of() {
  local name="$1"
  $P podman stats --no-stream --format '{{.CPUPerc}}' "$name" 2>/dev/null | tr -d '%' | cut -d. -f1
}

restart_count() {
  $P podman inspect "$1" --format '{{.RestartCount}}' 2>/dev/null || echo 0
}

started_at() {
  $P podman inspect "$1" --format '{{.State.StartedAt}}' 2>/dev/null || echo ""
}

# --- состояние (streak, last_restarts, last_started, capped) ---
STREAK=0; LAST_RESTARTS=0; LAST_STARTED=""; CAPPED=0
# shellcheck disable=SC1090
[ -f "$STATE_FILE" ] && . "$STATE_FILE"

save_state() {
  printf 'STREAK=%s\nLAST_RESTARTS=%s\nLAST_STARTED=%q\nCAPPED=%s\n' \
    "$STREAK" "$LAST_RESTARTS" "$LAST_STARTED" "$CAPPED" > "$STATE_FILE"
}

# --- контейнер не существует / не запущен ---
STATUS="$($P podman inspect "$CONTAINER" --format '{{.State.Status}}' 2>/dev/null || echo missing)"
if [ "$STATUS" != "running" ]; then
  if [ "$STATUS" != "exited" ] && [ "$STATUS" != "missing" ]; then
    log "WARN $CONTAINER в состоянии $STATUS — сторож ждёт"
  fi
  # цикл перезапусков: счётчик растёт, контейнер не running
  R="$(restart_count "$CONTAINER")"
  if [ "$R" -gt "$LAST_RESTARTS" ] 2>/dev/null; then
    log "ALERT $CONTAINER перезапускался: RestartCount $LAST_RESTARTS -> $R (status=$STATUS)"
    if [ "$R" -ge 5 ]; then
      log "ACTION $CONTAINER достиг 5 перезапусков — оставляю лежать (цикл опасен для CPU)"
      $P podman stop "$CONTAINER" >/dev/null 2>&1 || true
    fi
    LAST_RESTARTS="$R"
  fi
  save_state
  exit 0
fi

# --- CPU ---
CPU="$(cpu_of "$CONTAINER")"; [ -z "$CPU" ] && CPU=0
PG_CPU=""
if [ -n "$PG_CONTAINER" ]; then PG_CPU="$(cpu_of "$PG_CONTAINER")"; fi

TOTAL=$CPU
[ -n "$PG_CPU" ] && TOTAL=$((CPU + PG_CPU))

if [ "$TOTAL" -ge "$HIGH_CPU" ]; then
  STREAK=$((STREAK + 1))
  log "WARN $CONTAINER CPU=${CPU}% ${PG_CONTAINER:+${PG_CONTAINER}=${PG_CPU}% }сумма=${TOTAL}% порог=${HIGH_CPU}% (подряд ${STREAK} мин)"
  if [ "$STREAK" -ge "$HIGH_WINDOW" ] && [ "$CAPPED" = "0" ]; then
    log "ACTION устойчивая нагрузка ${STREAK} мин — снижаю потолок $CONTAINER до ${LOW_CPUS} CPU"
    $P podman update --cpus "$LOW_CPUS" "$CONTAINER" >/dev/null 2>&1 \
      && CAPPED=1 \
      || log "ERR не удалось применить podman update"
  fi
else
  if [ "$CAPPED" = "1" ] && [ "$TOTAL" -le "$RECOVER_CPU" ]; then
    log "OK нагрузка спала (${TOTAL}%) — возвращаю потолок ${NORMAL_CPUS} CPU"
    $P podman update --cpus "$NORMAL_CPUS" "$CONTAINER" >/dev/null 2>&1 \
      && CAPPED=0 \
      || log "ERR не удалось вернуть потолок"
  fi
  STREAK=0
fi

# --- цикл перезапусков для running-контейнера (частые смены StartedAt) ---
S="$(started_at "$CONTAINER")"
R="$(restart_count "$CONTAINER")"
if [ -n "$LAST_STARTED" ] && [ "$S" != "$LAST_STARTED" ]; then
  log "WARN $CONTAINER перезапустился (StartedAt $LAST_STARTED -> $S, RestartCount=$R)"
fi
LAST_STARTED="$S"; LAST_RESTARTS="$R"
save_state