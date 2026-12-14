#!/bin/sh
# DO-162 (865de865): repo-sync для Board-пилота с проверяемой меткой последнего
# успешного внешнего fetch. Метка обновляется ТОЛЬКО после git fetch rc=0 и
# успешной проверки нужного ref; локальный опрос Board её не обновляет.
# Credentials не использует (публичный клон Chat; при необходимости — remote URL
# настраивается вне скрипта и в репозиторий не попадает).
set -u

REPO="${REPO:-/git/chat.git}"
REMOTE="${REMOTE:-origin}"
BRANCH="${BRANCH:-pilot/board-chat-shadow-candidate}"
SIGNAL="${SIGNAL:-$REPO/.last-fetch-ok}"
INTERVAL="${INTERVAL:-60}"

while true; do
  rc=1
  if git -C "$REPO" fetch --prune "$REMOTE" "+refs/heads/*:refs/heads/*"; then
    sha="$(git -C "$REPO" rev-parse --verify "refs/heads/$BRANCH^{commit}" 2>/dev/null || true)"
    if [ -n "$sha" ]; then
      ts="$(date -u +%FT%TZ)"
      tmp="${SIGNAL}.tmp.$$"
      printf '%s ref=%s sha=%s fetch_rc=0\n' "$ts" "$BRANCH" "$sha" > "$tmp" && mv "$tmp" "$SIGNAL"
      rc=0
    fi
  fi
  if [ "$rc" -ne 0 ]; then
    echo "repo-sync: fetch/ref verification failed at $(date -u +%FT%TZ); signal NOT updated" >&2
  fi
  sleep "$INTERVAL"
done
