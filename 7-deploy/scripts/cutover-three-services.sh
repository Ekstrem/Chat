#!/usr/bin/env bash
# cutover-three-services.sh — переключение Chat на три микросервиса (blue-green, откат одной командой)
#
# Использование на проде (пользователь deploy, rootless podman):
#   ./cutover-three-services.sh switch   # стоп старого chat → messages:8090 → туннель на edge 8089 → smoke
#   ./cutover-three-services.sh rollback # стоп новых → старт chat-app на 8090
#   ./cutover-three-services.sh status   # что сейчас запущено и куда смотрит туннель
#
# Требования до запуска switch: образы ghcr.io/ekstrem/chat.{messages,agents,accesscontrol}:budget-cqrs-<TAG>
# собраны локально на проде; edge-роутер Caddy на 127.0.0.1:8089 применён; БД chat_* инициализированы.
set -euo pipefail

TAG="${CHAT_CUTOVER_TAG:-d2ec4ee}"
EDGE_PORT="${CHAT_EDGE_PORT:-8089}"
OLD_NAME="chat-app"
MSG_NAME="chat-messages"
AGENTS_NAME="chat-agents"
ACCESS_NAME="chat-accesscontrol"
SVC_TOKEN_FILE="${CHAT_SERVICE_TOKEN_FILE:-$HOME/.chat-cutover/svc.token}"
NET="xdiary"
TUNNEL_KEY="$HOME/.ssh/id_ed25519_xdiary"

log() { printf '[cutover] %s\n' "$*"; }

dsn_parts() {
  local env_dsn
  env_dsn=$(podman inspect "$OLD_NAME" --format '{{range .Config.Env}}{{println .}}{{end}}' | grep '^ConnectionStrings__ReadDb=' | cut -d= -f2-)
  printf '%s\n' "$env_dsn"
}

jwt_key() {
  podman inspect "$OLD_NAME" --format '{{range .Config.Env}}{{println .}}{{end}}' | grep '^Jwt__SigningKey=' | cut -d= -f2-
}

run_service() {
  local name="$1" image="$2" port="$3" db="$4"; shift 4
  local key dsn
  key=$(jwt_key)
  dsn=$(dsn_parts)
  dsn="${dsn/;Database=*/};Database=$db"
  podman rm -f "$name" >/dev/null 2>&1 || true
  podman run -d --name "$name" --network "$NET" \
    -e ASPNETCORE_URLS="http://0.0.0.0:$port" -e AuthMode=required -e Jwt__SigningKey="$key" \
    -e ConnectionStrings__CommandDb="$dsn" -e ConnectionStrings__ReadDb="$dsn" \
    -e EventStore__SchemaName=Commands -e ReadStore__SchemaName=ReadModel \
    "$@" -p "127.0.0.1:$port:$port" "ghcr.io/ekstrem/chat.$image:budget-cqrs-$TAG" >/dev/null
  log "  $name: запущен на $port ($image:$TAG)"
}

hc() { curl -s -o /dev/null -m 6 -w '%{http_code}' "http://127.0.0.1:$1/hc"; }

switch_to_services() {
  log "1/6 стоп старого $OLD_NAME (образ сохраняется для отката)"
  podman stop "$OLD_NAME" >/dev/null || true

  log "2/6 поднимаю три сервиса"
  local svc=""
  [ -f "$SVC_TOKEN_FILE" ] && svc=$(cat "$SVC_TOKEN_FILE")
  run_service "$ACCESS_NAME" accesscontrol 8092 chat_access
  run_service "$AGENTS_NAME" agents 8091 chat_agents
  run_service "$MSG_NAME" messages 8090 chat_messages \
    -e "Services__AccessControl=http://$ACCESS_NAME:8092/" \
    -e "Services__AccessControlToken=$svc" -e Sse__HeartbeatMs=15000

  log "3/6 health"
  for p in 8092 8091 8090; do
    code=$(hc "$p")
    log "  /hc:$p = $code"
    [ "$code" = "200" ] || { log "ОШИБКА: сервис на $p не поднялся"; exit 1; }
  done

  log "4/6 smoke через edge :$EDGE_PORT"
  local code
  code=$(curl -s -o /dev/null -m 8 -w '%{http_code}' "http://127.0.0.1:$EDGE_PORT/agents/hc")
  log "  edge/agents/hc = $code"
  [ "$code" = "200" ] || { log "ОШИБКА: edge не маршрутизирует agents"; exit 1; }

  log "5/6 переключаю SSH-туннель 18090 -> $EDGE_PORT (на роли-машине)"
  log "  ВНИМАНИЕ: выполнить на роли-машине: перезапустить туннель на 127.0.0.1:$EDGE_PORT"
  log "  (watchdog/скрипт туннеля: -L 127.0.0.1:18090:127.0.0.1:$EDGE_PORT)"

  log "6/6 готово. Откат: $0 rollback"
}

rollback_to_monolith() {
  log "1/3 останавливаю сервисы"
  podman stop "$MSG_NAME" "$AGENTS_NAME" "$ACCESS_NAME" >/dev/null 2>&1 || true
  log "2/3 поднимаю старый $OLD_NAME"
  podman start "$OLD_NAME" >/dev/null || podman run -d --name "$OLD_NAME" --restart on-failure:5 \
    --memory 384m ghcr.io/ekstrem/chat:budget-cqrs-927d6fb >/dev/null || true
  log "3/3 health старого чата: /hc:8090 = $(hc 8090)"
  log "ВНИМАНИЕ: вернуть туннель на 127.0.0.1:8090"
}

status() {
  log "контейнеры:"; podman ps --format '  {{.Names}} {{.Ports}}' | grep -E "$OLD_NAME|$MSG_NAME|$AGENTS_NAME|$ACCESS_NAME" || true
  log "health: 8090=$(hc 8090) 8091=$(hc 8091) 8092=$(hc 8092) edge:${EDGE_PORT}=$(hc "$EDGE_PORT")"
}

case "${1:-status}" in
  switch) switch_to_services ;;
  rollback) rollback_to_monolith ;;
  status) status ;;
  *) echo "usage: $0 {switch|rollback|status}"; exit 2 ;;
esac
