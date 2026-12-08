#!/usr/bin/env bash
# deploy-chat.sh — выкатка Chat (BudgetCqrs) в сеть xdiary рядом со стеком XDairy.
#
# Гарантии (паттерн deploy-one.sh XDairy, DO-110):
#   1) podman pull выполняется ДО любого rm — образ не скачался, работающий
#      контейнер не тронут, rc=1;
#   2) БД/роль инициализируются идемпотентно (init-chat-db.sql) ДО пересоздания;
#   3) после старта проверяются State.Status=running и /hc=200 — иначе rc=1
#      и печатается команда отката;
#   4) предыдущий образ фиксируется в deploy-chat.state для --rollback.
#
# Использование:
#   ./deploy-chat.sh                # тег из images.lock, секреты из secrets/.env
#   ./deploy-chat.sh --dry-run      # показать план, ничего не менять
#   ./deploy-chat.sh --rollback     # вернуть предыдущий образ (из deploy-chat.state)
#
# Режим podman определяется по живому xdiary-pg (как в update.sh XDairy):
# rootless (VPS-1, пользователь deploy) или rootful (dev VPS-2, через sudo -n).
set -uo pipefail

HERE="$(cd "$(dirname "$0")" && pwd)"
LOCK_FILE="${LOCK_FILE:-$HERE/images.lock}"
ENV_FILE="${ENV_FILE:-$HERE/secrets/.env}"
STATE_FILE="${STATE_FILE:-$HERE/deploy-chat.state}"
CONTAINER="${CONTAINER:-chat-app}"
IMAGE_BASE="${IMAGE_BASE:-ghcr.io/ekstrem/chat}"
HOST_PORT="${CHAT_HTTP_PORT:-8090}"
HEALTH_URL="${HEALTH_URL:-http://127.0.0.1:${HOST_PORT}/hc}"
PULL_ATTEMPTS="${PULL_ATTEMPTS:-3}"
PULL_PAUSE="${PULL_PAUSE:-5}"

say() { echo "[deploy-chat] $*"; }
die() { echo "[deploy-chat] ОШИБКА: $*" >&2; exit 1; }

MODE="deploy"; [ "${1:-}" = "--dry-run" ] && MODE="dry"; [ "${1:-}" = "--rollback" ] && MODE="rollback"

# --- режим podman: rootless/rootful. Определяем по живому xdiary-pг в ОБОИХ сторах,
# с ретраями (rootless podman ps моргает: кейс prod 2026-11-30 — dry-run увидел
# rootless, повторный запуск сказал rootful и sudo-pull утянул образ в root-стор).
# Явный override: PODMAN_MODE=force-rootless|force-sudo.
PODMAN_MODE="${PODMAN_MODE:-auto}"
P=""
if [ "$PODMAN_MODE" = "force-sudo" ]; then
  P="sudo -n"; say "podman-режим: force-sudo"
elif [ "$PODMAN_MODE" = "force-rootless" ]; then
  P=""; say "podman-режим: force-rootless"
else
  found=""
  tries=1
  while [ "$tries" -le 3 ]; do
    if podman ps --format '{{.Names}}' 2>/dev/null | grep -qx 'xdiary-pg'; then found="rootless"; break; fi
    if sudo -n podman ps --format '{{.Names}}' 2>/dev/null | grep -qx 'xdiary-pg'; then found="sudo"; break; fi
    say "детекция: попытка $tries/3 — xdiary-pg не найден ни в rootless, ни в sudo, пауза 2 с"
    tries=$((tries + 1)); sleep 2
  done
  [ -n "$found" ] || die "xdiary-pg не найден ни в rootless, ни в sudo-сторе — не знаю, как деплоить"
  if [ "$found" = "sudo" ]; then P="sudo -n"; say "podman-режим: rootful (sudo -n)"; else say "podman-режим: rootless (без sudo)"; fi
fi

[ -f "$LOCK_FILE" ] || die "нет $LOCK_FILE"
[ -f "$ENV_FILE" ] || die "нет $ENV_FILE (скопируй из secrets/.env.example, chmod 600)"

TAG="$(awk '!/^#/ && $1=="chat" {print $2; exit}' "$LOCK_FILE")"
[ -n "$TAG" ] || die "в $LOCK_FILE нет строки chat"
IMG="$IMAGE_BASE:$TAG"

if [ "$MODE" = "rollback" ]; then
  [ -f "$STATE_FILE" ] || die "нет $STATE_FILE — предыдущий образ не зафиксирован"
  PREV="$(awk '$1=="chat" {print $2; exit}' "$STATE_FILE")"
  [ -n "$PREV" ] || die "в $STATE_FILE нет прошлого образа chat"
  # PREV может быть и тегом, и image-Id (state пишет Id из image inspect).
  # Id нельзя пуллить как тег (кейс 2026-12-01: manifest unknown) — берём локально.
  if $P podman image exists "$IMAGE_BASE:$PREV" 2>/dev/null; then
    IMG_PREV="$IMAGE_BASE:$PREV"
  elif $P podman image exists "$PREV" 2>/dev/null; then
    IMG_PREV="$PREV"
  else
    die "прошлый образ $PREV не найден локально и как тег"
  fi
  say "откат chat на $IMG_PREV"
  $P podman rm -f "$CONTAINER" >/dev/null 2>&1 || true
  $P podman run -d --name "$CONTAINER" --network xdiary --restart unless-stopped \
    -p "127.0.0.1:${HOST_PORT}:8080" "$IMG_PREV" >/dev/null || die "не поднялся на $IMG_PREV"
  say "готово: откат на $IMG_PREV"
  exit 0
fi

# --- секреты ---
# shellcheck disable=SC1090
set -a; . "$ENV_FILE"; set +a
: "${CHAT_DB_PASSWORD:?в $ENV_FILE нет CHAT_DB_PASSWORD}"

# --- предпосылки: сеть, живой pg, БД/роль ---
$P podman network ls --format '{{.Name}}' | grep -qx 'xdiary' || die "нет сети xdiary (см. README 7-deploy XDairy)"
$P podman exec xdiary-pg pg_isready -h 127.0.0.1 -p 5432 >/dev/null || die "xdiary-pg не отвечает (pg_isready)"

say "init-chat-db.sql (идемпотентно: роль chat + БД chat)"
$P podman exec -i xdiary-pg psql -U postgres -v ON_ERROR_STOP=1 \
  -v chat_db_password="$CHAT_DB_PASSWORD" < "$HERE/init-chat-db.sql" > /dev/null \
  || die "init-chat-db.sql упал (пароль/права?)"

say "сервис: chat | тег: $TAG | образ: $IMG"
CUR_IMG="$($P podman inspect "$CONTAINER" --format '{{.ImageName}}' 2>/dev/null || true)"
say "сейчас: ${CUR_IMG:-<контейнера нет>}"
[ "$MODE" = "dry" ] && { say "DRY-RUN: pull + пересоздание $CONTAINER (ничего не меняю)"; exit 0; }

# --- 1) pull ДО rm ---
attempt=1; pulled=0
while [ "$attempt" -le "$PULL_ATTEMPTS" ]; do
  if $P podman pull -q "$IMG" >/dev/null 2>&1; then pulled=1; break; fi
  say "pull: попытка $attempt/$PULL_ATTEMPTS не удалась — пауза ${PULL_PAUSE} с"
  attempt=$((attempt + 1)); sleep "$PULL_PAUSE"
done
[ "$pulled" = "1" ] || { say "pull не удался: $IMG — контейнер НЕ тронут"; exit 1; }

# --- 2) фиксируем предыдущий образ для отката ---
if [ -n "$CUR_IMG" ]; then
  CUR_ID="$($P podman image inspect "$CUR_IMG" --format '{{.Id}}' 2>/dev/null || true)"
  if [ -n "$CUR_ID" ]; then
    awk -v t="$CUR_ID" '$1=="chat" {$2=t; found=1} {print} END {if (!found) print "chat " t}' \
      "$STATE_FILE" > "$STATE_FILE.tmp" 2>/dev/null && mv "$STATE_FILE.tmp" "$STATE_FILE" \
      || echo "chat $CUR_ID" >> "$STATE_FILE"
    say "для отката записан id: $CUR_ID"
  fi
fi

# --- 3) пересоздание ---
# Лимиты (защита от троттлинга хостера, решение владельца 08.12):
#  --memory 384m      — .NET держит 195–222 МБ; 256 МБ было 83% лимита (риск OOM)
#  --cpus ${CHAT_CPUS} — жёсткий потолок CPU: даже при шторме миграций контейнер
#                       не может выйти за него, хост не получает 80%+ нагрузки
#  --restart on-failure:5 — НЕ бесконечный цикл: при падении миграций после 5 попыток
#                       контейнер остаётся лежать, а не жжёт CPU вечно
$P podman rm -f "$CONTAINER" >/dev/null 2>&1 || true
# CPU-лимит применяется ТОЛЬКО если CHAT_CPUS задан и не пустой:
# на rootless-хостах без делегированного контроллера cpu podman падает
# («requested cgroup controller cpu is not available») — тогда потолок CPU
# обеспечивает сторож (scripts/chat-cpu-watchdog.sh), а не cgroup.
CPU_ARG=""
[ -n "${CHAT_CPUS-}" ] && CPU_ARG="--cpus ${CHAT_CPUS}"
$P podman run -d --name "$CONTAINER" \
  --network xdiary \
  --restart on-failure:5 \
  --memory "${CHAT_MEMORY:-384m}" \
  $CPU_ARG \
  --pids-limit 512 \
  --read-only --tmpfs /tmp \
  -p "127.0.0.1:${HOST_PORT}:8080" \
  --env ASPNETCORE_ENVIRONMENT=BudgetCqrs \
  --env "BypassAuth=${CHAT_BYPASS_AUTH:-true}" ${JWT_SIGNING_KEY:+--env "Jwt__SigningKey=${JWT_SIGNING_KEY}"} \
  --env "AuthMode=${AUTH_MODE:-bypass}" \
  --env "ConnectionStrings__CommandDb=Host=xdiary-pg;Port=5432;Database=chat;Username=chat;Password=${CHAT_DB_PASSWORD}" \
  --env "ConnectionStrings__ReadDb=Host=xdiary-pg;Port=5432;Database=chat;Username=chat;Password=${CHAT_DB_PASSWORD}" \
  "$IMG" >/dev/null || die "podman run упал"

# --- 4) пост-проверка: running + /hc=200 (деплой — транзиент: ждём до 30 с) ---
STATE=""; HEALTH="000"
for i in $(seq 1 10); do
  sleep 3
  STATE="$($P podman inspect "$CONTAINER" --format '{{.State.Status}}' 2>/dev/null || true)"
  HEALTH="$(curl -s -o /dev/null -m 5 -w '%{http_code}' "$HEALTH_URL" 2>/dev/null || echo 000)"
  [ "$HEALTH" = "200" ] && break
done
say "проверка: status=${STATE:-?} health=$HEALTH (ожидали running + 200)"
if [ "$STATE" != "running" ] || [ "$HEALTH" != "200" ]; then
  say "не поднялся штатно — логи: $P podman logs $CONTAINER | tail -40"
  say "откат: $0 --rollback"
  exit 1
fi
say "готово: $CONTAINER на $IMG (running, /hc=200, loopback:${HOST_PORT})"
