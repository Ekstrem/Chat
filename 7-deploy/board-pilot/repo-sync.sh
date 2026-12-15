#!/bin/sh
# DO-162 (865de865, a4bcc866): repo-sync для Board-пилота с проверяемой меткой
# последнего успешного внешнего fetch. Метка успеха обновляется ТОЛЬКО после
# git fetch rc=0, успешной проверки нужного ref и успешной записи+rename файла.
# Локальный опрос Board её не обновляет. Credentials не использует.
# Дополнительно на каждом цикле пишется ЕДИНЫЙ атомарный статус
#   .last-fetch-status.json: {schema,lastSuccess,lastAttempt}, чтобы Board не
#   склеивал два файла из разных циклов. Только безопасные коды, без stderr/URL/
#   секретов. Если lastSuccess нет/нечитаем — API должен вернуть unknown/stale,
#   а не healthy; при известном отказе fetch lastSuccess сохраняется.
set -u

REPO="${REPO:-/git/chat.git}"
REMOTE="${REMOTE:-origin}"
BRANCH="${BRANCH:-pilot/board-chat-shadow-candidate}"
SIGNAL="${SIGNAL:-$REPO/.last-fetch-ok}"
STATUS="${STATUS:-$REPO/.last-fetch-status.json}"
INTERVAL="${INTERVAL:-60}"

LAST_OK_REF=""
LAST_OK_SHA=""
LAST_OK_AT=""

load_last_success() {
  LAST_OK_REF=""; LAST_OK_SHA=""; LAST_OK_AT=""
  if [ -r "$SIGNAL" ]; then
    line="$(cat "$SIGNAL" 2>/dev/null || true)"
    LAST_OK_AT="$(printf '%s\n' "$line" | awk '{print $1}')"
    LAST_OK_REF="$(printf '%s\n' "$line" | sed -n 's/.* ref=\([^ ]*\).*/\1/p')"
    LAST_OK_SHA="$(printf '%s\n' "$line" | sed -n 's/.* sha=\([^ ]*\).*/\1/p')"
    if [ -z "$LAST_OK_AT" ] || [ -z "$LAST_OK_REF" ] || [ -z "$LAST_OK_SHA" ]; then
      LAST_OK_REF=""; LAST_OK_SHA=""; LAST_OK_AT=""
    fi
  fi
}

write_status() {
  result="$1"; code="$2"; aref="$3"; asha="$4"; aat="$5"
  tmp="${STATUS}.tmp.$$"
  if [ -n "$LAST_OK_REF" ] && [ -n "$LAST_OK_SHA" ] && [ -n "$LAST_OK_AT" ]; then
    success="{\"ref\":\"$LAST_OK_REF\",\"sha\":\"$LAST_OK_SHA\",\"atUtc\":\"$LAST_OK_AT\"}"
  else
    success=null
  fi
  if [ "$result" = "ok" ]; then
    attempt="{\"atUtc\":\"$aat\",\"result\":\"ok\",\"errorCode\":null,\"ref\":\"$aref\",\"sha\":\"$asha\"}"
  else
    attempt="{\"atUtc\":\"$aat\",\"result\":\"error\",\"errorCode\":\"$code\",\"ref\":\"$aref\"}"
  fi
  line="{\"schema\":\"fetch-status-v1\",\"lastSuccess\":$success,\"lastAttempt\":$attempt}"
  if printf '%s\n' "$line" > "$tmp" && mv "$tmp" "$STATUS"; then
    return 0
  fi
  rm -f "$tmp" 2>/dev/null || true
  echo "repo-sync: status write/rename failed for $STATUS at $(date -u +%FT%TZ)" >&2
  return 1
}

publish_status() {
  if ! write_status "$1" "$2" "$3" "$4" "$5"; then
    echo "repo-sync: fatal: status publication failed; exiting non-zero" >&2
    rm -f "$STATUS" 2>/dev/null || true
    exit 1
  fi
}

load_last_success

while true; do
  ts="$(date -u +%FT%TZ)"
  if ! git -C "$REPO" fetch --prune "$REMOTE" "+refs/heads/*:refs/heads/*"; then
    echo "repo-sync: git fetch failed at $ts; signal NOT updated" >&2
    publish_status error fetch_failed "$BRANCH" "" "$ts"
  else
    sha="$(git -C "$REPO" rev-parse --verify "refs/heads/$BRANCH^{commit}" 2>/dev/null || true)"
    if [ -z "$sha" ]; then
      echo "repo-sync: fetch rc=0 but ref refs/heads/$BRANCH not found at $ts; signal NOT updated" >&2
      publish_status error ref_missing "$BRANCH" "" "$ts"
    else
      ts="$(date -u +%FT%TZ)"
      tmp="${SIGNAL}.tmp.$$"
      if printf '%s ref=%s sha=%s fetch_rc=0\n' "$ts" "$BRANCH" "$sha" > "$tmp" && mv "$tmp" "$SIGNAL"; then
        LAST_OK_REF="$BRANCH"; LAST_OK_SHA="$sha"; LAST_OK_AT="$ts"
        publish_status ok "" "$BRANCH" "$sha" "$ts"
      else
        rm -f "$tmp" 2>/dev/null || true
        echo "repo-sync: signal write/rename failed for $SIGNAL at $ts; signal NOT updated" >&2
        publish_status error marker_write_failed "$BRANCH" "$sha" "$ts"
      fi
    fi
  fi
  sleep "$INTERVAL"
done
