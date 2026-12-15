#!/bin/sh
# DO-162 (865de865, a4bcc866): repo-sync для Board-пилота с проверяемой меткой
# последнего успешного внешнего fetch. Метка успеха обновляется ТОЛЬКО после
# git fetch rc=0, успешной проверки нужного ref и успешной записи+rename файла.
# Локальный опрос Board её не обновляет. Credentials не использует.
# Дополнительно на каждом цикле пишется safe-статус последней попытки:
#   .last-fetch-attempt: at=<UTC> result=ok ref=<branch> sha=<commit>
#                        at=<UTC> result=error code=<fetch_failed|ref_missing|marker_write_failed> ref=<branch>
# (только безопасные коды, без stderr/URL/секретов). Без файла попытки Board
# не должен выдумывать lastAttempt; lastSuccess при ошибке сохраняется.
set -u

REPO="${REPO:-/git/chat.git}"
REMOTE="${REMOTE:-origin}"
BRANCH="${BRANCH:-pilot/board-chat-shadow-candidate}"
SIGNAL="${SIGNAL:-$REPO/.last-fetch-ok}"
ATTEMPT="${ATTEMPT:-$REPO/.last-fetch-attempt}"
INTERVAL="${INTERVAL:-60}"

write_attempt() {
  result="$1"; code="$2"; ref="$3"; sha="$4"; at="$5"
  tmp="${ATTEMPT}.tmp.$$"
  if [ "$result" = "ok" ]; then
    line="$at result=ok ref=$ref sha=$sha"
  else
    line="$at result=error code=$code ref=$ref"
    if [ -n "$sha" ]; then line="$line sha=$sha"; fi
  fi
  if printf '%s\n' "$line" > "$tmp" && mv "$tmp" "$ATTEMPT"; then
    return 0
  fi
  rm -f "$tmp" 2>/dev/null || true
  echo "repo-sync: attempt write/rename failed for $ATTEMPT at $(date -u +%FT%TZ)" >&2
  return 1
}

while true; do
  ts="$(date -u +%FT%TZ)"
  if ! git -C "$REPO" fetch --prune "$REMOTE" "+refs/heads/*:refs/heads/*"; then
    echo "repo-sync: git fetch failed at $ts; signal NOT updated" >&2
    write_attempt error fetch_failed "$BRANCH" "" "$ts" || true
  else
    sha="$(git -C "$REPO" rev-parse --verify "refs/heads/$BRANCH^{commit}" 2>/dev/null || true)"
    if [ -z "$sha" ]; then
      echo "repo-sync: fetch rc=0 but ref refs/heads/$BRANCH not found at $ts; signal NOT updated" >&2
      write_attempt error ref_missing "$BRANCH" "" "$ts" || true
    else
      ts="$(date -u +%FT%TZ)"
      tmp="${SIGNAL}.tmp.$$"
      if printf '%s ref=%s sha=%s fetch_rc=0\n' "$ts" "$BRANCH" "$sha" > "$tmp" && mv "$tmp" "$SIGNAL"; then
        write_attempt ok "" "$BRANCH" "$sha" "$ts" || true
      else
        rm -f "$tmp" 2>/dev/null || true
        echo "repo-sync: signal write/rename failed for $SIGNAL at $ts; signal NOT updated" >&2
        write_attempt error marker_write_failed "$BRANCH" "$sha" "$ts" || true
      fi
    fi
  fi
  sleep "$INTERVAL"
done
